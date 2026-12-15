using Eling.Backend.Shell;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// The shell-job home: the dashboard dev server is a managed shell job whose
/// record survives a backend restart.
/// </summary>
/// <remarks>
/// The reconcile loop still owns the health policy; this home only maps its
/// "start / stop / is it alive" questions onto the file-backed job registry.
/// The job is identified by <see cref="DashboardTag"/> plus the repo root, so a
/// new backend generation adopts the same process instead of spawning a
/// competitor.
/// </remarks>
internal sealed class ShellJobFrontendProcessHome : IFrontendProcessHome
{
    /// <summary>Marks the dashboard dev-server job in the shared registry.</summary>
    public const string DashboardTag = "dashboard-dev";

    /// <summary>
    /// The Turbopack fatal that proves a wedged dev server rather than a
    /// compile error: matched case-insensitively against the job log.
    /// </summary>
    private const string TurbopackFatalMarker = "unexpected Turbopack error";

    /// <summary>The dashboard's rebuildable Next.js cache, relative to the repo root.</summary>
    private static readonly string DashboardCachePath =
        Path.Combine("src", "frontend", "Eling.Dashboard", ".next");

    private readonly ShellJobStore _shellStore;
    private readonly ShellJobLauncher _shellLauncher;
    private readonly ShellProcessProbe _shellProbe;
    private readonly string _repoRoot;
    private readonly string _command;

    private ShellJobRecord? _shellJob;

    public ShellJobFrontendProcessHome(
        ShellJobStore store,
        ShellJobLauncher launcher,
        ShellProcessProbe probe,
        string repoRoot,
        string command = "pnpm dev:frontend")
    {
        _shellStore = store;
        _shellLauncher = launcher;
        _shellProbe = probe;
        _repoRoot = Path.GetFullPath(repoRoot);
        _command = command;
    }

    public bool IsAlive =>
        _shellJob is { Status: ShellJobStatus.Running } job
        && _shellProbe.Check(job.Pid, job.ProcessStartTicks) == ShellProcessState.Live;

    public DateTimeOffset? StartedAt => _shellJob?.StartedAt;

    public bool TracksDetachedJob => true;

    public void Adopt(ILogger logger)
    {
        if (IsAlive) return;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        _shellJob = _shellStore.List()
            .Where(job => job.Tag == DashboardTag
                && job.Status == ShellJobStatus.Running
                && string.Equals(Path.GetFullPath(job.WorkingDirectory), _repoRoot, comparison))
            .OrderByDescending(job => job.StartedAt)
            .FirstOrDefault(job => _shellProbe.Check(job.Pid, job.ProcessStartTicks) == ShellProcessState.Live);

        if (_shellJob is { } adopted)
        {
            logger.LogInformation(
                "adopted dashboard dev shell job {JobId} (pid {Pid}, started {StartedAt})",
                adopted.Id, adopted.Pid, adopted.StartedAt);
        }
    }

    public void Start(int backendPort, ILogger logger)
    {
        var record = _shellLauncher.Start(
            _command,
            _repoRoot,
            new Dictionary<string, string> { ["ELING_BACKEND_PORT"] = backendPort.ToString() },
            DashboardTag);

        _shellJob = record.Status == ShellJobStatus.Running ? record : null;

        if (_shellJob is null)
        {
            logger.LogWarning(
                "dashboard dev shell job did not start (status {Status})", record.Status);
            return;
        }

        logger.LogInformation(
            "started dashboard dev shell job {JobId} (pid {Pid}) for {Command}",
            record.Id, record.Pid, _command);
    }

    public void Stop(ILogger logger)
    {
        var job = _shellJob;
        _shellJob = null;
        if (job is null) return;

        // Re-read under the store lock: the record may have been reconciled to
        // Exited/Lost since it was adopted.
        var current = _shellStore.Get(job.Id);
        if (current is null || current.Status != ShellJobStatus.Running) return;

        if (_shellProbe.Check(current.Pid, current.ProcessStartTicks) == ShellProcessState.Live)
        {
            logger.LogInformation(
                "stopping dashboard dev shell job {JobId} (pid {Pid})", current.Id, current.Pid);
            _shellProbe.KillTree(current.Pid);
        }

        _shellStore.Update(current.Id, record => record.Status == ShellJobStatus.Running
            ? record with
            {
                Status = ShellJobStatus.Stopped,
                FinishedAt = DateTimeOffset.UtcNow,
                StopReason = "frontend-restart"
            }
            : record);
    }

    public bool IsWedged(ILogger logger)
    {
        if (_shellJob is not { Status: ShellJobStatus.Running } job) return false;

        try
        {
            // contains searches the whole job log and returns its last
            // matches; any match proves the fatal happened in this job.
            return _shellStore.ReadTail(job.Id, tail: 5, maxBytes: 65_536, contains: TurbopackFatalMarker)
                .Lines.Length > 0;
        }
        catch (KeyNotFoundException ex)
        {
            logger.LogDebug(
                ex, "dashboard dev shell job {JobId} was forgotten while checking for a wedge", job.Id);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "could not read the log of dashboard dev shell job {JobId}", job.Id);
            return false;
        }
    }

    public void ClearBuildCache(ILogger logger)
    {
        var cache = Path.Combine(_repoRoot, DashboardCachePath);
        if (!Directory.Exists(cache)) return;

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                Directory.Delete(cache, recursive: true);
                logger.LogInformation("cleared the dashboard build cache at {Path}", cache);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    logger.LogWarning(ex, "could not clear the dashboard build cache at {Path}", cache);
                    return;
                }

                logger.LogDebug(
                    ex, "dashboard build cache still locked (attempt {Attempt}); retrying", attempt);
                Thread.Sleep(300);
            }
        }
    }
}
