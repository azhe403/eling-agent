using System.Text;
using System.Text.Json;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Shell;

/// <summary>
/// File-backed registry of long-running jobs. The dashboard host and each MCP
/// stdio host hold their own instance over the same file, so every mutation is
/// serialized by an OS-level lock file and follows a read-modify-write under
/// that lock. Atomic rename prevents torn writes; the lock prevents lost ones.
/// </summary>
public sealed class ShellJobStore
{
    private const int MaxFinishedJobs = 50;
    private static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly object _shellGate = new();
    private readonly string _shellRoot;
    private readonly string _shellRegistryPath;
    private readonly ShellProcessProbe _shellProbe;
    private readonly ILogger<ShellJobStore>? _shellLogger;
    private readonly Func<DateTimeOffset> _shellClock;

    private List<ShellJobRecord> _shellJobs = [];
    private DateTime? _shellStamp;

    public ShellJobStore(
        UserScope userScope,
        ShellProcessProbe probe,
        ILogger<ShellJobStore>? logger,
        Func<DateTimeOffset>? clock = null)
    {
        _shellRoot = Path.Combine(userScope.ConfigRoot, "shell-jobs");
        _shellRegistryPath = Path.Combine(_shellRoot, "registry.json");
        _shellProbe = probe;
        _shellLogger = logger;
        _shellClock = clock ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_shellRoot);
        Reclaim();
    }

    /// <summary>
    /// Re-adopts jobs that were running when the previous backend process
    /// exited. The registry is the authority, not an in-memory task list: a
    /// live pid with matching start ticks stays Running and remains stoppable
    /// by this host. Called on construction and on every read.
    /// </summary>
    public IReadOnlyList<ShellJobRecord> Reclaim()
    {
        var jobs = List();
        var reclaimed = jobs.Count(job => job.Status == ShellJobStatus.Running);
        if (reclaimed > 0)
        {
            _shellLogger?.LogInformation(
                "Reclaimed {Count} running shell job(s) after host start", reclaimed);
        }

        return jobs;
    }

    public string JobDirectory => _shellRoot;

    public IReadOnlyList<ShellJobRecord> List()
        => Read(() => _shellJobs.OrderByDescending(job => job.StartedAt).ToList().AsReadOnly());

    public ShellJobRecord? Get(string id)
        => Read(() => _shellJobs.FirstOrDefault(job => job.Id == id));

    public ShellJobRecord Add(ShellJobRecord record)
        => Write(() =>
        {
            _shellJobs.Add(record);
            return record;
        });

    public ShellJobRecord Update(string id, Func<ShellJobRecord, ShellJobRecord> mutate)
        => Write(() =>
        {
            var index = FindIndex(id);
            var updated = mutate(_shellJobs[index]);
            _shellJobs[index] = updated;
            return updated;
        });

    /// <summary>Removes the record and its files; running jobs must be stopped first.</summary>
    public bool Forget(string id)
        => Write(() =>
        {
            var index = FindIndex(id);
            if (_shellJobs[index].Status == ShellJobStatus.Running)
            {
                throw new InvalidOperationException($"Job {id} is still running; stop it before forgetting it.");
            }

            var record = _shellJobs[index];
            _shellJobs.RemoveAt(index);
            DeleteFiles(record);
            return true;
        });

    public ShellJobLogTail ReadTail(string id, int tail, int maxBytes)
        => ReadTailRecord(id, tail, maxBytes);

    private ShellJobLogTail ReadTailRecord(string id, int tail, int maxBytes)
    {
        // Only the registry snapshot is taken under the cross-process lock.
        // The log itself can be large and is written continuously; reading it
        // under the lock would block every other host's start/stop.
        var record = Read(() => _shellJobs.FirstOrDefault(job => job.Id == id)
            ?? throw new KeyNotFoundException($"Unknown job {id}."));

        var clampedTail = Math.Clamp(tail, 1, 2_000);
        var clampedMaxBytes = Math.Clamp(maxBytes, 1_024, 1_048_576);
        var lines = ReadLinesShared(record.LogPath, clampedMaxBytes);
        var selected = new List<string>();
        var bytes = 0;
        var truncated = lines.Length > clampedTail;

        for (var i = lines.Length - 1; i >= 0 && selected.Count < clampedTail; i--)
        {
            var lineBytes = Encoding.UTF8.GetByteCount(lines[i]) + 1;
            if (bytes + lineBytes > clampedMaxBytes)
            {
                truncated = true;
                break;
            }

            selected.Add(lines[i]);
            bytes += lineBytes;
        }

        selected.Reverse();
        return new ShellJobLogTail(id, record.Status, [.. selected], truncated);
    }

    /// <summary>
    /// The writing shell holds the log open for the life of the job, so the
    /// reader must explicitly allow sharing rather than using File.ReadAllLines.
    /// </summary>
    private static string ReadTextShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Reads only the tail of a log, never the whole file. A partial first line
    /// (the one the byte window cuts through) is dropped rather than shown
    /// mangled; the writer may still be appending it.
    /// </summary>
    private static string[] ReadLinesShared(string path, int maxBytes)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var skip = Math.Max(0, stream.Length - maxBytes);
        stream.Position = skip;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return skip > 0 && lines.Length > 0 ? lines[1..] : lines;
    }

    private int FindIndex(string id)
    {
        var index = _shellJobs.FindIndex(job => string.Equals(job.Id, id, StringComparison.Ordinal));
        if (index < 0)
        {
            throw new KeyNotFoundException($"Unknown job {id}.");
        }

        return index;
    }

    private TResult Read<TResult>(Func<TResult> body)
        => WithLock(() =>
        {
            // Same rule as writes: another process may have written within one
            // timestamp tick, so never trust the cached snapshot under a read.
            LoadLocked(force: true);
            var changed = ReconcileLocked();
            changed |= RetainLocked();
            if (changed)
            {
                PersistLocked();
            }

            return body();
        });

    private TResult Write<TResult>(Func<TResult> body)
        => WithLock(() =>
        {
            // A write must always re-read under the lock: two processes can
            // write within one filesystem timestamp tick, so a stamp-only
            // check would let a stale snapshot overwrite the other's change.
            LoadLocked(force: true);
            ReconcileLocked();
            RetainLocked();
            var result = body();
            PersistLocked();
            return result;
        });

    private TResult WithLock<TResult>(Func<TResult> body)
    {
        lock (_shellGate)
        {
            using var fileLock = AcquireLock();
            return body();
        }
    }

    /// <summary>
    /// Exclusive handle for one read-modify-write. The operating system drops
    /// the handle when a process dies, so there is no stale-lock TTL; callers
    /// retry briefly and report exhaustion rather than writing unlocked.
    /// </summary>
    private FileStream AcquireLock()
    {
        var path = _shellRegistryPath + ".lock";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.DeleteOnClose);
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(25);
            }
        }

        throw new IOException($"Could not acquire the shell registry lock at {path}.");
    }

    private void LoadLocked(bool force = false)
    {
        if (!File.Exists(_shellRegistryPath))
        {
            _shellJobs = [];
            PersistLocked();
            return;
        }

        var stamp = File.GetLastWriteTimeUtc(_shellRegistryPath);
        if (!force && _shellStamp == stamp)
        {
            return;
        }

        var document = JsonSerializer.Deserialize<RegistryDocument>(
            File.ReadAllText(_shellRegistryPath), JsonOptions);
        _shellJobs = document?.Jobs ?? [];
        _shellStamp = stamp;
    }

    private void PersistLocked()
    {
        var document = new RegistryDocument { Jobs = _shellJobs };
        var temporary = _shellRegistryPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(temporary, _shellRegistryPath, overwrite: true);
        _shellStamp = File.GetLastWriteTimeUtc(_shellRegistryPath);
    }

    private bool ReconcileLocked()
    {
        var changed = false;
        var now = _shellClock();

        for (var i = 0; i < _shellJobs.Count; i++)
        {
            var record = _shellJobs[i];
            if (record.Status != ShellJobStatus.Running)
            {
                continue;
            }

            // The launcher records the row before starting the process; a
            // missing pid means "pending", not "dead".
            if (record.Pid <= 0)
            {
                continue;
            }

            if (_shellProbe.Check(record.Pid, record.ProcessStartTicks) == ShellProcessState.Live)
            {
                continue;
            }

            int? exitCode = null;
            var status = ShellJobStatus.Lost;
            if (File.Exists(record.ExitCodePath))
            {
                var text = ReadTextShared(record.ExitCodePath).Trim();
                if (!int.TryParse(text, out var parsed))
                {
                    // The shell creates the file then writes the number; a
                    // reconciliation in that window must not latch on Lost.
                    Thread.Sleep(20);
                    text = ReadTextShared(record.ExitCodePath).Trim();
                }

                if (int.TryParse(text, out parsed))
                {
                    exitCode = parsed;
                    status = ShellJobStatus.Exited;
                }
            }

            _shellJobs[i] = record with { Status = status, ExitCode = exitCode, FinishedAt = now };
            _shellLogger?.LogInformation(
                "Shell job {JobId} reconciled to {Status} (exit {ExitCode})",
                record.Id, status, exitCode);
            changed = true;
        }

        return changed;
    }

    private bool RetainLocked()
    {
        var now = _shellClock();
        var running = _shellJobs.Where(job => job.Status == ShellJobStatus.Running).ToList();
        var finished = _shellJobs
            .Where(job => job.Status != ShellJobStatus.Running)
            .Where(job => now - job.StartedAt <= RetentionWindow)
            .OrderByDescending(job => job.StartedAt)
            .Take(MaxFinishedJobs)
            .ToList();

        var kept = running.Concat(finished).ToList();
        var removed = _shellJobs.Except(kept).ToList();
        if (removed.Count == 0)
        {
            return false;
        }

        foreach (var record in removed)
        {
            DeleteFiles(record);
        }


        _shellJobs = kept;
        return true;
    }

    private void DeleteFiles(ShellJobRecord record)
    {
        TryDelete(record.LogPath);
        TryDelete(record.ExitCodePath);
        var jobDirectory = Path.GetDirectoryName(record.LogPath) ?? _shellRoot;
        TryDelete(Path.Combine(jobDirectory, $"{record.Id}.cmd"));
        TryDelete(Path.Combine(jobDirectory, $"{record.Id}.sh"));
        TryDelete(Path.Combine(jobDirectory, $"{record.Id}.stdout"));
        TryDelete(Path.Combine(jobDirectory, $"{record.Id}.stderr"));
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job file could not be deleted: {Path}", path);
        }
        catch (UnauthorizedAccessException ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job file could not be deleted: {Path}", path);
        }
    }

    private sealed record RegistryDocument
    {
        public List<ShellJobRecord> Jobs { get; init; } = [];
    }
}
