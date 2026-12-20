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

    /// <summary>
    /// A lost job has no exit record and nothing to inspect later, so it goes
    /// after three days instead of the normal seven. The anchor is when it was
    /// noticed as lost, falling back to its start when that is unknown.
    /// </summary>
    private static readonly TimeSpan LostRetentionWindow = TimeSpan.FromDays(3);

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
    private readonly TimeSpan _shellLockTimeout;

    private List<ShellJobRecord> _shellJobs = [];
    private DateTime? _shellStamp;

    public ShellJobStore(
        UserScope userScope,
        ShellProcessProbe probe,
        ILogger<ShellJobStore>? logger,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? lockTimeout = null)
    {
        _shellRoot = Path.Combine(userScope.ConfigRoot, "shell-jobs");
        _shellRegistryPath = Path.Combine(_shellRoot, "registry.json");
        _shellProbe = probe;
        _shellLogger = logger;
        _shellClock = clock ?? (() => DateTimeOffset.UtcNow);
        _shellLockTimeout = lockTimeout ?? TimeSpan.FromSeconds(10);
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
            // The job object handle belongs to the record: drop it with it.
            ShellJobObjects.Release(id);
            DeleteFiles(record);
            return true;
        });

    public ShellJobLogTail ReadTail(
        string id, int tail, int maxBytes, string? contains = null, long? sinceOffset = null)
    {
        // Only the registry snapshot is taken under the cross-process lock.
        // The log itself can be large and is written continuously; reading it
        // under the lock would block every other host's start/stop.
        var record = Read(() => _shellJobs.FirstOrDefault(job => job.Id == id)
            ?? throw new KeyNotFoundException($"Unknown job {id}."));

        var read = ShellJobLogReader.Read(
            record.LogPath,
            Math.Clamp(tail, 1, 2_000),
            Math.Clamp(maxBytes, 1_024, 1_048_576),
            contains,
            sinceOffset,
            record.Status == ShellJobStatus.Running);

        return new ShellJobLogTail(id, record.Status, read.Lines, read.Truncated, read.NextOffset);
    }

    /// <summary>
    /// The environment a job was started with, kept as a sidecar next to its log
    /// so a restart reruns it with the same values. It is deliberately absent
    /// from <see cref="ShellJobRecord"/>: every answer that returns a record
    /// would otherwise carry values that may be secrets.
    /// </summary>
    public void SaveEnvironment(string id, IReadOnlyDictionary<string, string> environment)
    {
        var document = new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase);
        File.WriteAllText(EnvironmentPath(id), JsonSerializer.Serialize(document, JsonOptions));
    }

    /// <summary>The stored environment, or an empty map for jobs started without one.</summary>
    public IReadOnlyDictionary<string, string> ReadEnvironment(string id)
    {
        var path = EnvironmentPath(id);
        if (!File.Exists(path))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(ReadTextShared(path), JsonOptions)
                ?? new Dictionary<string, string>();
        }
        catch (JsonException ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job {JobId} has an unreadable environment file; restarting without it", id);
            return new Dictionary<string, string>();
        }
    }

    private string EnvironmentPath(string id) => Path.Combine(_shellRoot, $"{id}.env.json");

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
    /// the handle when a process dies, so there is no stale-lock TTL; a busy
    /// registry is waited out with a bounded backoff and then reported, never
    /// written without the lock.
    /// </summary>
    private FileStream AcquireLock()
    {
        var path = _shellRegistryPath + ".lock";
        var deadline = Environment.TickCount64 + (long)_shellLockTimeout.TotalMilliseconds;
        var delay = 10;
        while (true)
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
            catch (IOException ex) when (Environment.TickCount64 < deadline)
            {
                _shellLogger?.LogDebug(
                    ex,
                    "Shell job registry lock is held by another process; retrying in {DelayMs} ms",
                    delay);
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 250);
            }
            catch (IOException ex)
            {
                throw new IOException(
                    $"The shell job registry lock stayed busy for {_shellLockTimeout.TotalSeconds:0.#} s; another Eling process is writing it.",
                    ex);
            }
        }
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
            .Where(job => job.Status != ShellJobStatus.Lost
                || now - (job.FinishedAt ?? job.StartedAt) <= LostRetentionWindow)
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
        TryDelete(Path.Combine(jobDirectory, $"{record.Id}.env.json"));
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
