using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace Eling.Core.Logging;

public sealed class RollingDailyFileSink : ILogEventSink, IDisposable
{
    private const int DefaultRetainedDays = 7;
    private const string DefaultActiveFileName = "eling.log";
    private const string DefaultArchivePrefix = "eling";
    private const string DefaultOutputTemplate = ElingLoggingConfig.DefaultOutputTemplate;

    private readonly string _logsDirectory;
    private readonly string _activeFileName;
    private readonly string _archivePrefix;
    private readonly int _retainedDays;
    private readonly ITextFormatter _formatter;
    private readonly LogFormat _format;
    private readonly object _syncRoot = new();

    private DateTime _currentDate;
    private FileStream? _fileStream;
    private StreamWriter? _writer;
    private bool _disposed;

    private static readonly Regex TextDateRegex = new(@"^\d{4}-\d{2}-\d{2}", RegexOptions.Compiled);
    private static readonly Regex JsonlDateRegex = new(@"^\{?""Timestamp"":""(?<date>\d{4}-\d{2}-\d{2})", RegexOptions.Compiled);

    public RollingDailyFileSink(
        string logsDirectory,
        string activeFileName = DefaultActiveFileName,
        string archivePrefix = DefaultArchivePrefix,
        int retainedDays = DefaultRetainedDays,
        ITextFormatter? formatter = null,
        LogFormat format = LogFormat.Text
    )
    {
        _logsDirectory = logsDirectory;
        _activeFileName = activeFileName;
        _archivePrefix = archivePrefix;
        _retainedDays = retainedDays;
        _formatter = formatter ?? new MessageTemplateTextFormatter(DefaultOutputTemplate);
        _format = format;
        _currentDate = DateTime.Today;

        Directory.CreateDirectory(_logsDirectory);
        PerformRolloverWithCrossProcessLock(_currentDate);
        EnsureActiveStreamOpen();
    }

    /// <summary>
    /// The format this sink writes, which also selects the active file's
    /// extension and the date pattern used to split archived lines.
    /// </summary>
    public LogFormat Format => _format;

    /// <summary>Absolute path of the active file this sink appends to.</summary>
    public string ActiveFilePath => Path.Combine(_logsDirectory, _activeFileName);

    public void Emit(LogEvent logEvent)
    {
        if (_disposed) return;

        lock (_syncRoot)
        {
            var eventDate = logEvent.Timestamp.LocalDateTime.Date;
            if (eventDate != _currentDate)
            {
                Rollover(eventDate);
            }

            if (_writer == null)
            {
                EnsureActiveStreamOpen();
            }

            if (_writer != null)
            {
                _formatter.Format(logEvent, _writer);
                _writer.Flush();
            }
        }
    }

    public void CheckRollover(DateTime targetDate)
    {
        lock (_syncRoot)
        {
            if (targetDate != _currentDate)
            {
                Rollover(targetDate);
            }
            else
            {
                PerformRolloverWithCrossProcessLock(targetDate);
            }
        }
    }

    private void Rollover(DateTime newDate)
    {
        CloseActiveStream();
        PerformRolloverWithCrossProcessLock(newDate);
        _currentDate = newDate;
        EnsureActiveStreamOpen();
    }

    private void EnsureActiveStreamOpen()
    {
        if (_writer != null || _disposed) return;

        var activePath = Path.Combine(_logsDirectory, _activeFileName);
        try
        {
            // FileShare.Delete is what lets another Eling process archive or
            // rotate this file while it is still open here. Without it the
            // handle blocks Move and Delete outright on Windows, which is how
            // a format switch (or a rollover) leaves a large active file that
            // belongs to no archive and is therefore never pruned.
            _fileStream = new FileStream(
                activePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(_fileStream, Encoding.UTF8) { AutoFlush = true };
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Failed to open active log file {0}: {1}", activePath, ex.Message);
        }
    }

    private void CloseActiveStream()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Failed to close log writer: {0}", ex.Message);
        }
        finally
        {
            _writer = null;
        }

        try
        {
            _fileStream?.Dispose();
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Failed to dispose log stream: {0}", ex.Message);
        }
        finally
        {
            _fileStream = null;
        }
    }

    private void PerformRolloverWithCrossProcessLock(DateTime today)
    {
        var mutexName = "Local\\Eling_Log_Rollover_" + GetDirectoryHash(_logsDirectory);
        Mutex? mutex = null;
        var acquired = false;

        try
        {
            mutex = new Mutex(false, mutexName);
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            RotateAndPruneLogsUnderLock(today);
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Log rollover skipped (OS mutex unavailable): {0}", ex.Message);
            // Best-effort in case of OS mutex restrictions
            RotateAndPruneLogsUnderLock(today);
        }
        finally
        {
            if (acquired && mutex != null)
            {
                try { mutex.ReleaseMutex(); } catch (Exception ex) { SelfLog.WriteLine("Failed to release log rollover mutex: {0}", ex.Message); }
            }
            mutex?.Dispose();
        }
    }

    private void RotateAndPruneLogsUnderLock(DateTime today)
    {
        var activePath = Path.Combine(_logsDirectory, _activeFileName);
        if (File.Exists(activePath))
        {
            TryRotateActiveLog(activePath, today);
        }

        PruneOldLogs(today);
    }

    private void TryRotateActiveLog(string activePath, DateTime today)
    {
        var tempPath = activePath + ".rotating";
        try
        {
            // Stream the file line by line: a multi-gigabyte active log must never be
            // held in memory (it once pushed the process past 2 GB at startup).
            var dateRegex = _format == LogFormat.Jsonl ? JsonlDateRegex : TextDateRegex;
            if (StartsOnOrAfter(activePath, dateRegex, today)) return;

            var archiveExtension = _format == LogFormat.Jsonl ? ".jsonl" : ".log";
            var archiveWriters = new Dictionary<string, StreamWriter>();
            var movedPriorLines = false;
            try
            {
                using (var input = new FileStream(activePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(input, Encoding.UTF8))
                using (var todayOut = new StreamWriter(new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None), Encoding.UTF8))
                {
                    string? currentLineDate = null;
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var match = dateRegex.Match(line);
                        if (match.Success)
                        {
                            currentLineDate = _format == LogFormat.Jsonl ? match.Groups["date"].Value : match.Value;
                        }

                        if (currentLineDate != null && DateTime.TryParse(currentLineDate, out var parsedDate) && parsedDate.Date < today.Date)
                        {
                            var dateKey = parsedDate.Date.ToString("yyyy-MM-dd");
                            if (!archiveWriters.TryGetValue(dateKey, out var writer))
                            {
                                var archivePath = Path.Combine(_logsDirectory, $"{_archivePrefix}-{dateKey}{archiveExtension}");
                                writer = new StreamWriter(new FileStream(archivePath, FileMode.Append, FileAccess.Write, FileShare.Read), Encoding.UTF8);
                                archiveWriters[dateKey] = writer;
                            }

                            writer.WriteLine(line);
                            movedPriorLines = true;
                        }
                        else
                        {
                            todayOut.WriteLine(line);
                        }
                    }
                }
            }
            finally
            {
                foreach (var writer in archiveWriters.Values)
                {
                    writer.Dispose();
                }
            }

            if (!movedPriorLines)
            {
                return;
            }

            // Replace the active file in place (other processes may hold it open).
            using var source = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var target = new FileStream(activePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            source.CopyTo(target);
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Log rollover skipped (transient file lock): {0}", ex.Message);
        }
        finally
        {
            try { File.Delete(tempPath); } catch (Exception ex) { SelfLog.WriteLine("Could not remove the rollover temp file: {0}", ex.Message); }
        }
    }

    /// <summary>
    /// True when the file's first dated line is not from an earlier day. The log is
    /// append-only, so there is nothing to archive then, and a start need not read
    /// and copy hundreds of megabytes to find that out.
    /// </summary>
    private bool StartsOnOrAfter(string activePath, Regex dateRegex, DateTime today)
    {
        using var input = new FileStream(activePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(input, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var match = dateRegex.Match(line);
            if (!match.Success) continue;
            var date = _format == LogFormat.Jsonl ? match.Groups["date"].Value : match.Value;
            if (DateTime.TryParse(date, out var parsed)) return parsed.Date >= today.Date;
        }

        return false;
    }

    private void PruneOldLogs(DateTime today)
    {
        try
        {
            if (!Directory.Exists(_logsDirectory)) return;

            var cutoff = today.Date.AddDays(-_retainedDays);
            var globs = _format == LogFormat.Jsonl
                ? new[] { $"{_archivePrefix}-*.log", $"{_archivePrefix}-*.jsonl" }
                : new[] { $"{_archivePrefix}-*.log" };
            foreach (var glob in globs)
            foreach (var filePath in Directory.GetFiles(_logsDirectory, glob))
            {
                var fileName = Path.GetFileNameWithoutExtension(filePath);
                if (fileName.StartsWith($"{_archivePrefix}-", StringComparison.OrdinalIgnoreCase))
                {
                    var datePart = fileName[(_archivePrefix.Length + 1)..];
                    if (DateTime.TryParse(datePart, out var logDate))
                    {
                        if (logDate.Date < cutoff)
                        {
                            try { File.Delete(filePath); } catch (Exception ex) { SelfLog.WriteLine("Failed to delete archived log {0}: {1}", filePath, ex.Message); }
                        }
                    }
                    else if (File.GetLastWriteTime(filePath).Date < cutoff)
                    {
                        try { File.Delete(filePath); } catch (Exception ex) { SelfLog.WriteLine("Failed to delete archived log {0}: {1}", filePath, ex.Message); }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Failed to prune archived logs: {0}", ex.Message);
        }
    }

    private static string GetDirectoryHash(string directory)
    {
        var fullPath = Path.GetFullPath(directory).ToLowerInvariant();
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath));
        return Convert.ToHexString(bytes)[..16];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_syncRoot)
        {
            CloseActiveStream();
        }
    }
}
