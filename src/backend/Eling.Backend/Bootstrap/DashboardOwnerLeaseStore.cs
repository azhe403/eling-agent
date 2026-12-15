using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Eling.Core.Scope;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Cross-process ownership store for the dashboard port. Every read and write
/// runs under the named mutex <c>Global\eling-dashboard-owner-leases</c>, and a
/// write lands atomically through a <c>.tmp</c> file followed by a move, so a
/// crash or two concurrent writers can never leave a torn lease file.
/// </summary>
/// <remarks>
/// The file holds at most one record per port. A stale record is not dropped on
/// sight: once the TTL has passed, the recorded owner's PID and start ticks are
/// probed so a live holder with a delayed heartbeat keeps its lease until the
/// hard grace (four TTLs). There is no background sweeper; staleness is resolved
/// by the next acquire or read, both of which sweep under the gate.
/// </remarks>
public sealed class DashboardOwnerLeaseStore
{
    private const string MutexName = @"Global\eling-dashboard-owner-leases";
    private const string TempSuffix = ".tmp";
    private const int DefaultTtlMilliseconds = 30_000;
    private const int HardGraceMultiplier = 4;
    private const int FileRetryAttempts = 3;
    private const int FileRetryDelayMilliseconds = 15;

    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);
    private static readonly Mutex Gate = new(initiallyOwned: false, MutexName);

    private readonly string _filePath;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DashboardOwnerLeaseStore>? _logger;
    private readonly Func<string, string> _readFile;
    private readonly Action<string, string> _writeFile;
    private readonly HashSet<string> _warnedExpiredLeases = new(StringComparer.Ordinal);

    public DashboardOwnerLeaseStore(
        string filePath,
        TimeProvider? timeProvider = null,
        ILogger<DashboardOwnerLeaseStore>? logger = null,
        Func<string, string>? readFile = null,
        Action<string, string>? writeFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _readFile = readFile ?? File.ReadAllText;
        _writeFile = writeFile ?? File.WriteAllText;
    }

    /// <summary>The machine-global lease file every backend process resolves to the same path.</summary>
    public static string DefaultFilePath
        => Path.Combine(CentralAgentDirectory.Resolve(), "dashboard-owner-lease.json");

    /// <summary>
    /// Sweeps an unheld record for <paramref name="port"/> and issues a fresh
    /// lease, or returns <see langword="null"/> when a competitor still holds
    /// the port. A competitor's record is never returned as if we acquired it.
    /// <paramref name="ttlMilliseconds"/> is the TTL in milliseconds (the env-var
    /// unit) and is persisted on the record as whole seconds.
    /// </summary>
    public Task<DashboardOwnerLease?> TryAcquireAsync(
        int port,
        int pid,
        long startTicks,
        int ttlMilliseconds = DefaultTtlMilliseconds,
        CancellationToken ct = default)
        => Task.FromResult(WithGate(() =>
        {
            ct.ThrowIfCancellationRequested();
            var data = LoadCore();
            var now = _timeProvider.GetUtcNow();
            var sweptAny = SweepStaleLocked(data, now);

            if (data.Leases.Any(l => l.Port == port))
            {
                if (sweptAny) SaveCore(data);
                return null;
            }

            var acquired = new DashboardOwnerLease(
                Ulid.NewUlid().ToString(),
                port,
                pid,
                startTicks,
                now,
                now,
                ttlMilliseconds / 1000);
            data.Leases.Add(acquired);
            SaveCore(data);
            return acquired;
        }));

    /// <summary>
    /// View of the recorded owner for a port, for diagnostics and waiting peers.
    /// Peers poll this method without ever calling acquire, so it sweeps stale
    /// records under the gate and persists that sweep before answering.
    /// </summary>
    public Task<DashboardOwnerLease?> ReadAsync(int port, CancellationToken ct = default)
        => Task.FromResult(WithGate(() =>
        {
            ct.ThrowIfCancellationRequested();
            var data = LoadCore();
            if (SweepStaleLocked(data, _timeProvider.GetUtcNow())) SaveCore(data);
            return data.Leases.FirstOrDefault(l => l.Port == port);
        }));

    /// <summary>
    /// Every live lease in the file. The workspaces page shows all dashboard
    /// ports a workspace holds (eling and eling dev side by side), so a reader
    /// needs ownership across processes, not for one port. Sweeps stale records
    /// under the gate exactly like <see cref="ReadAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<DashboardOwnerLease>> ReadAllAsync(CancellationToken ct = default)
        => Task.FromResult(WithGate<IReadOnlyList<DashboardOwnerLease>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var data = LoadCore();
            if (SweepStaleLocked(data, _timeProvider.GetUtcNow())) SaveCore(data);
            return data.Leases.ToList();
        }));

    /// <summary>
    /// Extends the heartbeat only for the exact holder: lease id, PID and start
    /// ticks must all match, and the lease must not have passed its hard grace.
    /// </summary>
    public Task<bool> HeartbeatAsync(string leaseId, int pid, long startTicks, CancellationToken ct = default)
        => Task.FromResult(WithGate(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(leaseId)) return false;

            var data = LoadCore();
            var idx = data.Leases.FindIndex(l => string.Equals(l.LeaseId, leaseId, StringComparison.Ordinal));
            if (idx < 0) return false;

            var lease = data.Leases[idx];
            if (lease.ProcessId != pid || lease.ProcessStartTicks != startTicks) return false;

            var now = _timeProvider.GetUtcNow();
            // A late heartbeat inside hard grace proves the owner is alive and
            // resumes normal liveness; only hard grace revokes it outright.
            if (BeyondHardGrace(lease, now)) return false;

            data.Leases[idx] = lease with { LastHeartbeat = now };
            SaveCore(data);
            _warnedExpiredLeases.Remove(leaseId);
            return true;
        }));

    /// <summary>Removes a lease only when both its id and owning PID match.</summary>
    public Task<bool> ReleaseAsync(string leaseId, int pid, CancellationToken ct = default)
        => Task.FromResult(WithGate(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(leaseId)) return false;

            var data = LoadCore();
            var idx = data.Leases.FindIndex(l => string.Equals(l.LeaseId, leaseId, StringComparison.Ordinal));
            if (idx < 0 || data.Leases[idx].ProcessId != pid) return false;

            data.Leases.RemoveAt(idx);
            _warnedExpiredLeases.Remove(leaseId);
            SaveCore(data);
            return true;
        }));

    /// <summary>
    /// Drops revocable records for every port under the caller's gate. Shared
    /// by acquire and read so both clear a dead owner's lease the same way;
    /// returns true when the file needs saving.
    /// </summary>
    private bool SweepStaleLocked(LeaseStoreData data, DateTimeOffset now)
    {
        var sweptAny = false;
        foreach (var lease in data.Leases.ToList())
        {
            if (!IsRevocable(lease, now)) continue;
            data.Leases.Remove(lease);
            _warnedExpiredLeases.Remove(lease.LeaseId);
            sweptAny = true;
            _logger?.LogDebug(
                "Dropping expired dashboard owner lease {LeaseId} on port {Port}.",
                lease.LeaseId,
                lease.Port);
        }

        return sweptAny;
    }

    private static bool IsExpired(DashboardOwnerLease lease, DateTimeOffset now)
        => now - lease.LastHeartbeat > TimeSpan.FromSeconds(lease.TtlSeconds);

    private static bool BeyondHardGrace(DashboardOwnerLease lease, DateTimeOffset now)
        => now - lease.LastHeartbeat > TimeSpan.FromSeconds(HardGraceMultiplier * (long)lease.TtlSeconds);

    private bool IsRevocable(DashboardOwnerLease lease, DateTimeOffset now)
    {
        if (BeyondHardGrace(lease, now)) return true;
        if (!IsExpired(lease, now)) return false;

        // Zero ticks mean the owner's start time could not be probed, so its
        // identity cannot be confirmed: never release it early on that basis.
        // Only hard grace above can reclaim such a lease.
        if (lease.ProcessStartTicks <= 0) return false;

        // An expired heartbeat alone is not enough: a live holder with matching
        // start ticks keeps the lease until hard grace. Only a gone/reused
        // owner (or an unprobeable one) makes it revocable at the TTL boundary.
        var ownerMatches = OwnerStillMatches(lease);
        if (ownerMatches && _warnedExpiredLeases.Add(lease.LeaseId))
        {
            // Logged once per lease: every waiting peer's poll re-evaluates this
            // lease, and a WARN per poll drowned the log in repeats.
            _logger?.LogWarning(
                "Dashboard owner lease {LeaseId} on port {Port} has an expired heartbeat but process {Pid} is still alive with matching start ticks; keeping it until hard grace.",
                lease.LeaseId,
                lease.Port,
                lease.ProcessId);
        }

        return !ownerMatches;
    }

    private bool OwnerStillMatches(DashboardOwnerLease lease)
    {
        if (lease.ProcessId <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(lease.ProcessId);
            return process.StartTime.ToUniversalTime().Ticks == lease.ProcessStartTicks;
        }
        catch (Exception ex) when (ex is ArgumentException
                                   or InvalidOperationException
                                   or Win32Exception
                                   or NotSupportedException)
        {
            _logger?.LogDebug(
                ex,
                "Cannot confirm dashboard owner process {Pid} for lease {LeaseId}; treating it as gone.",
                lease.ProcessId,
                lease.LeaseId);
            return false;
        }
    }

    private T WithGate<T>(Func<T> action)
    {
        var held = false;
        try
        {
            held = EnterGate();
            return action();
        }
        finally
        {
            // Only release what this call actually took: a timed-out waiter
            // must not disturb the process's mutex ownership accounting.
            if (held) Gate.ReleaseMutex();
        }
    }

    private bool EnterGate()
    {
        try
        {
            if (!Gate.WaitOne(GateTimeout))
            {
                throw new TimeoutException(
                    $"Timed out after {GateTimeout} waiting for the dashboard owner lease gate.");
            }

            return true;
        }
        catch (AbandonedMutexException ex)
        {
            // The previous holder died inside the gate. The file is atomic, so
            // what is on disk is whole and we now own the gate.
            _logger?.LogDebug(ex, "Acquired the dashboard owner lease gate after it was abandoned; continuing.");
            return true;
        }
    }

    private LeaseStoreData LoadCore()
    {
        // Read directly rather than probing File.Exists first: an I/O or
        // permission failure must propagate so a peer keeps waiting instead of
        // mistaking an unreadable lease for a free port and overwriting a live
        // owner. Only a genuinely absent file and corrupt JSON mean "empty".
        // A short retry rides out the brief sharing violation another process
        // causes while it replaces the file.
        string json;
        try
        {
            json = ReadWithRetry();
        }
        catch (Exception ex) when (ex is JsonException
                                   or FileNotFoundException
                                   or DirectoryNotFoundException)
        {
            _logger?.LogDebug(
                ex,
                "Dashboard owner lease file at {Path} is missing or contains invalid JSON; treating it as empty.",
                _filePath);
            return new LeaseStoreData();
        }

        if (string.IsNullOrWhiteSpace(json)) return new LeaseStoreData();
        try
        {
            return JsonSerializer.Deserialize<LeaseStoreData>(json, JsonDefaults.Shared) ?? new LeaseStoreData();
        }
        catch (JsonException ex)
        {
            _logger?.LogDebug(
                ex,
                "Dashboard owner lease file at {Path} is missing or contains invalid JSON; treating it as empty.",
                _filePath);
            return new LeaseStoreData();
        }
    }

    private string ReadWithRetry()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return _readFile(_filePath);
            }
            catch (Exception ex) when (IsTransientFileError(ex) && attempt < FileRetryAttempts)
            {
                _logger?.LogDebug(
                    ex,
                    "Transient failure reading the dashboard owner lease file at {Path}; retrying ({Attempt}/{Attempts}).",
                    _filePath,
                    attempt,
                    FileRetryAttempts);
                Thread.Sleep(FileRetryDelayMilliseconds);
            }
        }
    }

    private void SaveCore(LeaseStoreData data)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = _filePath + TempSuffix;
        var json = JsonSerializer.Serialize(data, JsonDefaults.Shared);

        // The rename is the fragile step: a reader or antivirus scan holding the
        // destination for a moment makes Move throw, and a single failure used to
        // drop ownership. Retry briefly, then surface the failure.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _writeFile(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
                return;
            }
            catch (Exception ex) when (IsTransientFileError(ex) && attempt < FileRetryAttempts)
            {
                _logger?.LogDebug(
                    ex,
                    "Transient failure writing the dashboard owner lease file at {Path}; retrying ({Attempt}/{Attempts}).",
                    _filePath,
                    attempt,
                    FileRetryAttempts);
                Thread.Sleep(FileRetryDelayMilliseconds);
            }
        }
    }

    private static bool IsTransientFileError(Exception ex)
        => ex switch
        {
            FileNotFoundException or DirectoryNotFoundException => false,
            IOException or UnauthorizedAccessException => true,
            _ => false
        };

    private sealed class LeaseStoreData
    {
        public List<DashboardOwnerLease> Leases { get; set; } = [];
    }
}
