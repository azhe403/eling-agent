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

    /// <summary>
    /// The dashboard dev build's cache directory, relative to the repo root.
    /// Only the dev half of <c>.next</c> is rebuilt by a dev server, so a hard
    /// restart clears this and never the whole <c>.next</c>: the production
    /// export, the static chunks Next keeps outside the dev cache, and the
    /// Turbopack persistent cache (~600 MB) would otherwise be thrown away and
    /// every restart would cold-compile everything.
    /// </summary>
    private static readonly string DashboardDevCachePath =
        Path.Combine("src", "frontend", "Eling.Dashboard", ".next", "dev", "cache", "turbopack");

    /// <summary>
    /// The dev build directory, relative to the repo root - the fallback when
    /// the Turbopack cache directory is not the thing on disk.
    /// </summary>
    private static readonly string DashboardDevBuildPath =
        Path.Combine("src", "frontend", "Eling.Dashboard", ".next", "dev");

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
        // Scope: the dev build's Turbopack cache only. Clearing all of .next
        // discards the persistent cache (~600 MB) and forces every route to
        // cold-compile after a hard restart. When the Turbopack cache is not
        // on disk, the dev build directory is the fallback - still not the
        // whole .next.
        var turbopack = Path.Combine(_repoRoot, DashboardDevCachePath);
        var devBuild = Path.Combine(_repoRoot, DashboardDevBuildPath);
        var target = Directory.Exists(turbopack)
            ? turbopack
            : Directory.Exists(devBuild) ? devBuild : null;
        if (target is null) return;

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                Directory.Delete(target, recursive: true);
                logger.LogInformation("cleared the dashboard dev build cache at {Path}", target);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    logger.LogWarning(ex, "could not clear the dashboard dev build cache at {Path}", target);
                    return;
                }

                logger.LogDebug(
                    ex, "dashboard dev build cache still locked (attempt {Attempt}); retrying", attempt);
                Thread.Sleep(300);
            }
        }
    }
}
