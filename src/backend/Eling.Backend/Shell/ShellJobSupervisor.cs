using Eling.Core.Shell;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Shell;

/// <summary>
/// Enforces each job's restart policy, Docker-style. Owner-only: the dashboard
/// host starts it, and it is the single long-lived process watching the
/// machine-global registry; MCP hosts come and go. The registry is the
/// authority, so adoption after an Eling restart needs no in-memory handoff -
/// a still-running job is simply skipped, a dead one is reconciled and
/// restarted.
/// </summary>
/// <remarks>
/// One tick reads the registry. For every job with a policy other than
/// <see cref="ShellJobRestartPolicy.Off"/>:
/// <list type="bullet">
/// <item>Running: adopted, nothing to do.</item>
/// <item>First tick of this host: Always and UnlessStopped start (the latter
/// skipped after a manual stop); OnFailure waits, as in Docker.</item>
/// <item>Later ticks, after an observed exit: Always and UnlessStopped restart;
/// OnFailure only on a non-zero or unknown exit. A manual stop is honored by
/// every policy for the rest of this run.</item>
/// </list>
/// Restarts reuse the record (<c>restartOf</c>) and append to its log, and back
/// off 1 s doubling to 60 s per job, reset once a run lasted 10 s.
/// </remarks>
public sealed class ShellJobSupervisor : IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HealthyRun = TimeSpan.FromSeconds(10);

    private readonly ShellJobStore _shellStore;
    private readonly ShellJobLauncher _shellLauncher;
    private readonly ShellGuard _shellGuard;
    private readonly ILogger<ShellJobSupervisor>? _shellLogger;
    private readonly Dictionary<string, int> _shellFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _shellNextAttempt = new(StringComparer.Ordinal);
    private readonly object _shellSync = new();

    private CancellationTokenSource? _shellCts;
    private bool _shellFirstPass = true;
    private bool _shellStarted;
    private bool _disposed;

    public ShellJobSupervisor(
        ShellJobStore store,
        ShellJobLauncher launcher,
        ShellGuard guard,
        ILogger<ShellJobSupervisor>? logger)
    {
        _shellStore = store;
        _shellLauncher = launcher;
        _shellGuard = guard;
        _shellLogger = logger;
    }

    /// <summary>Starts the tick loop. Idempotent; a disposed supervisor cannot restart.</summary>
    public void Start()
    {
        lock (_shellSync)
        {
            if (_shellStarted || _disposed) return;
            _shellCts = new CancellationTokenSource();
            _shellStarted = true;
            _ = Task.Run(() => RunAsync(_shellCts.Token));
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            ReconcileOnce();
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                ReconcileOnce();
            }
        }
        catch (OperationCanceledException)
        {
            _shellLogger?.LogDebug("Shell job supervisor stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job supervisor stopped unexpectedly.");
        }
    }

    /// <summary>One pass over the registry. Internal so tests drive it without the timer.</summary>
    internal void ReconcileOnce()
    {
        IReadOnlyList<ShellJobRecord> records;
        try
        {
            records = _shellStore.List();
        }
        catch (Exception ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job supervisor could not read the registry.");
            return;
        }

        foreach (var record in records)
        {
            try
            {
                ReconcileOne(record);
            }
            catch (Exception ex)
            {
                // One broken row must not stop the rest, and the next tick retries.
                _shellLogger?.LogWarning(ex, "Shell job supervisor failed on job {JobId}.", record.Id);
            }
        }

        _shellFirstPass = false;
    }

    private void ReconcileOne(ShellJobRecord record)
    {
        if (record.RestartPolicy == ShellJobRestartPolicy.Off) return;
        if (record.Status == ShellJobStatus.Running) return;

        var now = DateTimeOffset.UtcNow;
        var manuallyStopped = record.StopReason == "stopped-by-user";

        if (_shellFirstPass)
        {
            // Docker never starts on-failure at daemon startup.
            if (record.RestartPolicy == ShellJobRestartPolicy.OnFailure) return;
            // unless-stopped keeps a manual stop across Eling restarts; always does not.
            if (record.RestartPolicy == ShellJobRestartPolicy.UnlessStopped && manuallyStopped) return;
        }
        else
        {
            if (manuallyStopped) return;
            if (record.RestartPolicy == ShellJobRestartPolicy.OnFailure && record.ExitCode == 0) return;
        }

        lock (_shellSync)
        {
            if (_shellNextAttempt.TryGetValue(record.Id, out var next) && next > now) return;
            // A run that lasted long enough proves the job healthy; the next
            // failure starts from a short delay again.
            if (record.StartedAt != default && now - record.StartedAt >= HealthyRun)
            {
                _shellFailures.Remove(record.Id);
                _shellNextAttempt.Remove(record.Id);
            }
        }

        var validation = _shellGuard.Validate(record.Command, record.WorkingDirectory, enforceDirectoryBoundary: false);
        if (!validation.Ok)
        {
            _shellLogger?.LogWarning(
                "Auto start of shell job {JobId} refused by the shell guard: {Code} {Error}",
                record.Id, validation.Code, validation.Error);
            return;
        }

        _shellLogger?.LogInformation(
            "Auto starting shell job {JobId} ({Policy}) from {Status}",
            record.Id, record.RestartPolicy, record.Status);

        var launched = _shellLauncher.Start(
            record.Command,
            validation.Directory ?? record.WorkingDirectory,
            _shellStore.ReadEnvironment(record.Id),
            record.Tag,
            restartOf: record.Id,
            appendLog: true);

        lock (_shellSync)
        {
            if (launched.Status == ShellJobStatus.Lost)
            {
                var attempts = _shellFailures.GetValueOrDefault(record.Id) + 1;
                _shellFailures[record.Id] = attempts;
                var delay = BackoffFor(attempts);
                _shellNextAttempt[record.Id] = DateTimeOffset.UtcNow + delay;
                _shellLogger?.LogWarning(
                    "Auto start of shell job {JobId} failed; retry in {DelaySeconds:0} s.",
                    record.Id, delay.TotalSeconds);
            }
            else
            {
                // Back off if it dies again quickly; the healthy-run check above resets it.
                var attempts = _shellFailures.GetValueOrDefault(record.Id) + 1;
                _shellFailures[record.Id] = attempts;
                _shellNextAttempt[record.Id] = DateTimeOffset.UtcNow + BackoffFor(attempts - 1);
            }
        }
    }

    /// <summary>The delay before the next auto start: 1 s doubling, capped at <see cref="MaxBackoff"/>.</summary>
    internal static TimeSpan BackoffFor(int attempts)
        => TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, Math.Pow(2, Math.Max(0, attempts))));

    public void Dispose()
    {
        lock (_shellSync)
        {
            if (_disposed) return;
            _disposed = true;
            try { _shellCts?.Cancel(); }
            catch (Exception ex) { _shellLogger?.LogWarning(ex, "Failed to cancel the shell job supervisor."); }
            try { _shellCts?.Dispose(); }
            catch (Exception ex) { _shellLogger?.LogWarning(ex, "Failed to dispose the shell job supervisor."); }
            _shellCts = null;
        }
    }
}
