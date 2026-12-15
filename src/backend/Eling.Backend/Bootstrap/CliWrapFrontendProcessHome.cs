using CliWrap;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// The legacy home: the dashboard dev server is a CliWrap child of the
/// backend process.
/// </summary>
/// <remarks>
/// Behaviour is the pre-flag behaviour, unchanged: the reconcile loop starts
/// <c>pnpm dev:frontend</c>, keeps the spawn task and root pid, and kills the
/// whole tree on restart. This is the revert path for
/// ELING_DASHBOARD_SPAWNER=backend.
/// </remarks>
internal sealed class CliWrapFrontendProcessHome : IFrontendProcessHome
{
    private readonly string _repoRoot;

    private Task? _running;
    private int? _rootProcessId;
    private DateTimeOffset? _startedAt;

    public CliWrapFrontendProcessHome(string repoRoot)
    {
        _repoRoot = repoRoot;
    }

    public bool IsAlive => _running is { IsCompleted: false };

    public DateTimeOffset? StartedAt => _startedAt;

    /// <remarks>
    /// A CliWrap child cannot outlive the backend process that owns its task,
    /// so there is nothing to adopt after a restart. A shell job left running
    /// from a previous shell-job run is deliberately ignored too: the port
    /// probe already describes that server, and stopping a job the user may
    /// have started on purpose would be surprising.
    /// </remarks>
    public void Adopt(ILogger logger)
    {
    }

    public void Start(int backendPort, ILogger logger)
    {
        logger.LogInformation(
            "spawning pnpm dev:frontend via CliWrap at {RepoRoot} -> port 4427 (backend {BackendPort})",
            _repoRoot, backendPort);

        _startedAt = DateTimeOffset.UtcNow;

        // Capture the root PID of the tree we are about to create. CliWrap
        // reports it once the process starts, and it is the only handle that
        // can take the whole tree down - see Stop.
        var rootProcessId = 0;
        var stderrTail = new FrontendStderrTail();
        _running = Cli.Wrap("pnpm")
            .WithArguments("dev:frontend")
            .WithWorkingDirectory(_repoRoot)
            .WithEnvironmentVariables(env => env.Set("ELING_BACKEND_PORT", backendPort.ToString()))
            .WithStandardOutputPipe(PipeTarget.ToDelegate(line => logger.LogInformation("[pnpm-dev] {Line}", line)))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
            {
                // Raw stderr stays available at DEBUG. Structural lines (blank
                // lines, braces, stack-frame markers) carry no information and
                // used to become several WARN records per dev-server error.
                if (FrontendReconcile.IsNoisyStderrLine(line)) return;
                stderrTail.Record(line);
                logger.LogDebug("[pnpm-dev:err] {Line}", line);
            }))
            .ExecuteAsync(
                _ => { },
                configureProcess: process => rootProcessId = process.Id)
            .Task;

        _rootProcessId = rootProcessId > 0 ? rootProcessId : null;

        // The spawn task is deliberately not awaited - the loop has to stay free
        // to probe - so its failure has to be observed here or the exception is
        // lost. One warning with the last meaningful stderr line replaces the
        // per-line flood that used to bury it.
        _ = _running.ContinueWith(
            task =>
            {
                var last = stderrTail.Last;
                var detail = string.IsNullOrEmpty(last) ? "" : $"; last stderr: {last}";
                logger.LogWarning(
                    "pnpm dev:frontend exited ({Status}); the reconcile loop will handle it{Detail}",
                    task.Exception?.GetBaseException().Message ?? task.Status.ToString(),
                    detail);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Kills the process tree this backend spawned, starting from its root.
    /// </summary>
    /// <remarks>
    /// This is the only kill that reliably releases port 4427. The listening
    /// socket belongs to a node process several levels down
    /// (<c>cmd -&gt; pnpm -&gt; cmd -&gt; pnpm -&gt; next dev -&gt; node</c>), so
    /// killing the process that netstat names as the port owner takes down the
    /// leaf and leaves every wrapper above it running - the port stays bound
    /// and the respawn dies with EADDRINUSE. Killing the root we started
    /// takes the whole chain with it.
    /// </remarks>
    public void Stop(ILogger logger)
    {
        if (_rootProcessId is not { } pid || pid <= 0)
        {
            // Nothing to kill: forget whatever identity is left.
            _running = null;
            _rootProcessId = null;
            _startedAt = null;
            return;
        }

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            logger.LogInformation(
                "[healthcheck] killing the frontend tree we spawned: pid={Pid} ({Name})",
                pid, process.ProcessName);
            process.Kill(entireProcessTree: true);
        }
        catch (ArgumentException)
        {
            // The tree is already gone - nothing to kill.
            logger.LogDebug("[healthcheck] the frontend tree we spawned (pid={Pid}) is already gone", pid);
        }
        catch (Exception ex)
        {
            // Keep the identity: the tree may still be alive, and IsAlive must
            // keep suppressing a competing spawn (the pre-flag behaviour).
            logger.LogWarning(ex, "[healthcheck] failed to kill the frontend tree we spawned (pid={Pid})", pid);
            return;
        }

        _running = null;
        _rootProcessId = null;
        _startedAt = null;
    }
}
