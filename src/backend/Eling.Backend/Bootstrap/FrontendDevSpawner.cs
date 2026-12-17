using System.Text.RegularExpressions;
using CliWrap.Buffered;
using Eling.Backend.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Keeps port 4427 serving the dashboard dev server.
/// </summary>
/// <remarks>
/// The loop reconciles rather than reacting to exits: every round probes 4427
/// and decides whether to spawn, restart, or leave it alone. The previous
/// version restarted only when the <c>pnpm</c> process returned, so a frontend
/// that was still alive but wedged was never touched. And because
/// <c>dotnet watch</c> restarts the backend without taking <c>pnpm dev</c>
/// down with it, the next generation saw 4427 still bound, decided there was
/// nothing to manage, and stopped supervising entirely.
///
/// The round is also blind to the difference between "not answering yet" and
/// "hung", which is why <see cref="StartupGracePeriod"/> exists: the probe only
/// describes a frontend that has had time to come up.
/// </remarks>
internal static class FrontendDevSpawner
{
    private const int FrontendPort = 4427;

    /// <summary>
    /// Poll interval while a freshly spawned frontend is still starting. Next.js
    /// builds routes on demand, so probing too early catches a process that is
    /// still compiling and wrongly concludes it is hung.
    /// </summary>
    private static readonly TimeSpan StartupPollInterval = TimeSpan.FromSeconds(5);

    /// <summary>Poll interval while the frontend is healthy.</summary>
    private static readonly TimeSpan HealthyPollInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Budget for a single probe. The probe accepts any answer, including the
    /// <c>307</c> that <c>/</c> returns, so a live server responds in
    /// milliseconds and this window is only ever spent on a server that has
    /// stopped reading requests at all.
    /// </summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long a spawn of our own is left alone before its silence counts as a
    /// hang. <c>pnpm</c> has to start node, Next.js has to bind 4427, and the
    /// first request may still be compiling, so a round that lands inside this
    /// window decides nothing: judging that startup with the probe alone made
    /// the loop kill a frontend that was three seconds from serving, respawn
    /// it, and repeat forever.
    /// </summary>
    private static readonly TimeSpan StartupGracePeriod = TimeSpan.FromSeconds(120);

    /// <summary>
    /// How long to wait for a killed process to release 4427 before spawning.
    /// Spawning into a port the previous generation still holds is what made
    /// <c>pnpm</c> exit 255 about a second after every restart, with no output.
    /// </summary>
    private static readonly TimeSpan PortFreeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Redirects are deliberately not followed. <c>/</c> answers 307 towards
    /// <c>/dashboard</c>, and following it made every probe compile the
    /// heaviest route: a compile slower than the timeout read as "hung", the
    /// loop killed a healthy server, and the respawn raced the still-living
    /// <c>next dev</c> child into EADDRINUSE.
    /// </summary>
    private static readonly HttpClient HttpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = ProbeTimeout,
    };

    /// <summary>
    /// The loop this process is running, or null when none is. Identity, not a
    /// flag: <see cref="TrySpawn"/> is called from inside the HTTP host's own
    /// restart loop, so two callers can overlap with the previous loop's exit.
    /// A plain flag cannot say who owns it - the exiting loop would clear a flag
    /// the new loop already set (starting a third loop), or clear its own flag
    /// after the new caller had already been turned away (leaving none at all,
    /// which is the silent auto-spawn disable this guard exists to prevent).
    /// </summary>
    private static Task? _loop;

    private static readonly object LoopGate = new();

    /// <summary>
    /// State carried across rounds. A class rather than a struct because async
    /// methods cannot take ref parameters.
    /// </summary>
    private sealed class FrontendSession
    {
        public int ConsecutiveFailures { get; set; }

        /// <summary>Consecutive rounds whose root probe answered 5xx.</summary>
        public int ConsecutiveServerErrors { get; set; }

        /// <summary>
        /// Consecutive rounds where 4427 answered but no live tracked job owned
        /// it - an orphan from a job reconciled to Lost, or a manual server.
        /// </summary>
        public int ConsecutiveUntrackedOwners { get; set; }

        /// <summary>
        /// Whether the entry route was already requested in the background for
        /// the current spawn, so Next.js compiled it before the first visit.
        /// </summary>
        public bool Prewarmed { get; set; }

        /// <summary>Consecutive probe rounds where 4427 listened but never answered.</summary>
        public int ConsecutiveSilentProbes { get; set; }

        /// <summary>
        /// Whether the frontend has answered a probe at least once since this
        /// spawn. Once it has, it has come up: a later silence is a hang, not a
        /// slow first compile, and the startup grace period must not shield it.
        /// </summary>
        public bool RespondedSinceSpawn { get; set; }
    }

    public static void TrySpawn(
        ProjectContext context,
        int backendPort,
        ILogger logger,
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var repoRoot = DevModeDetector.FindRepoRootWithPnpm();
        if (repoRoot is null) return;

        var spawner = FrontendReconcile.ResolveSpawner(
            Environment.GetEnvironmentVariable("ELING_DASHBOARD_SPAWNER"));
        logger.LogInformation("Frontend dev spawner: {Spawner}", spawner);

        IFrontendProcessHome home = spawner == FrontendSpawner.ShellJob
            ? new ShellJobFrontendProcessHome(
                services.GetRequiredService<ShellJobStore>(),
                services.GetRequiredService<ShellJobLauncher>(),
                services.GetRequiredService<ShellProcessProbe>(),
                repoRoot)
            : new CliWrapFrontendProcessHome(repoRoot);

        // Declared and constructed before the lock so the lambda below captures
        // a non-null local: a nullable captured by a closure is a real way for
        // this to NRE, and the compiler cannot prove the assignment happened.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (LoopGate)
        {
            if (_loop is { IsCompleted: false })
            {
                logger.LogDebug("Frontend dev reconcile loop already running in this process; not starting another");
                return;
            }

            _loop = started.Task;
        }

        // CancellationToken.None for the scheduling call: a cancelled token
        // would skip the delegate entirely and leave the guard above set with
        // no loop behind it. The loop observes the real token itself.
        _ = Task.Run(async () =>
        {
            try
            {
                await ReconcileLoopAsync(home, backendPort, logger, cancellationToken);
            }
            finally
            {
                lock (LoopGate)
                {
                    // Only the loop that owns the slot may release it. Whoever
                    // replaced us owns the slot now, and clearing it would hand
                    // the same slot to a third loop while theirs still runs.
                    if (ReferenceEquals(_loop, started.Task))
                        _loop = null;
                }

                started.TrySetResult();
            }
        }, CancellationToken.None);
    }

    private static async Task ReconcileLoopAsync(
        IFrontendProcessHome home,
        int backendPort,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var session = new FrontendSession();

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var delay = await ReconcileOnceAsync(session, home, backendPort, logger, cancellationToken);
                await Task.Delay(delay, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogInformation("Frontend dev reconcile loop stopped cleanly via cancellation");
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Frontend dev reconcile loop error; continuing to the next round");
                try
                {
                    await Task.Delay(FrontendReconcile.RestartDelayAfter(++session.ConsecutiveFailures), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static async Task<TimeSpan> ReconcileOnceAsync(
        FrontendSession session,
        IFrontendProcessHome home,
        int backendPort,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        // Idempotent: reattaches after a backend restart and picks up a job
        // restarted from the Shell Jobs page. Never adopts right after Stop -
        // the record is already Stopped then.
        home.Adopt(logger);

        var listening = await DevModeDetector.IsPortListeningAsync(FrontendPort, cancellationToken: cancellationToken);
        var status = listening ? await ProbeStatusAsync(cancellationToken) : null;
        var responding = status is not null;
        var starting = IsStarting(session, home);

        // A 5xx answer proves the process is alive but says nothing about
        // whether it can recover: only the job log can tell a wedge from a
        // compile error (see the hard restart below).
        if (status is >= 500)
            session.ConsecutiveServerErrors++;
        else
            session.ConsecutiveServerErrors = 0;

        // Next.js compiles a route on its first request. Warm the entry route
        // in the background once per spawn so the first visit does not pay for
        // it - only for a detached job, where the loop owns 4427.
        if (home.TracksDetachedJob && listening && responding && !session.Prewarmed)
        {
            session.Prewarmed = true;
            _ = PrewarmAsync(logger);
        }

        // [healthcheck] A frontend that has answered at least once has come up.
        // From then on, silence is a hang - not a slow first compile - so the
        // startup grace period stops applying and the healthcheck can act.
        if (responding)
        {
            session.RespondedSinceSpawn = true;
        }

        // [healthcheck] Track consecutive silent probes. A frontend that holds
        // 4427 but stops answering is hung — but a single silent probe can also
        // be a slow on-demand compile (>10s first hit). Only when the silent
        // streak reaches FrontendReconcile.SilentProbeThreshold do we kill.
        var silentProbe = listening && !responding && !starting;
        if (silentProbe)
        {
            session.ConsecutiveSilentProbes++;
        }
        else
        {
            session.ConsecutiveSilentProbes = 0;
        }

        var action = FrontendReconcile.Decide(
            listening, responding, starting, session.ConsecutiveSilentProbes);

        // 5xx for a whole streak plus a Turbopack fatal in the job's own log is
        // the one case the probe cannot distinguish from a compile error. Force
        // the normal restart path, but clear the build cache before the respawn.
        var hardRestart = false;
        if (action == FrontendAction.None
            && FrontendReconcile.ShouldHardRestart(session.ConsecutiveServerErrors, home.IsWedged(logger)))
        {
            logger.LogWarning(
                "[healthcheck] port {Port} answered 5xx for {Rounds} rounds and the job log shows a Turbopack fatal; forcing a clean restart",
                FrontendPort, session.ConsecutiveServerErrors);
            action = FrontendAction.Restart;
            hardRestart = true;
        }

        // The registry row can be Lost while the node tree still answers, or a
        // server may have been started by hand: the port is healthy but no live
        // job owns it, so adoption can never find it. Take it over after a
        // short streak instead of trusting the port.
        if (listening && responding && !home.IsAlive)
            session.ConsecutiveUntrackedOwners++;
        else
            session.ConsecutiveUntrackedOwners = 0;

        if (action == FrontendAction.None
            && home.TracksDetachedJob
            && FrontendReconcile.ShouldTakeOverUntrackedOwner(
                listening, responding, home.IsAlive, session.ConsecutiveUntrackedOwners))
        {
            logger.LogWarning(
                "[healthcheck] port {Port} answered while no live tracked job owned it for {Rounds} rounds; taking over the untracked server",
                FrontendPort, session.ConsecutiveUntrackedOwners);
            action = FrontendAction.Restart;
            hardRestart = status is >= 500;
            session.ConsecutiveUntrackedOwners = 0;
        }

        // [healthcheck] The streak is what separates "still compiling" from
        // "hung". Until it is proven, the frontend is left alone and re-probed
        // soon rather than killed.
        if (action == FrontendAction.None && listening && !responding)
        {
            // An unproven silence is a normal transient state, not a warning:
            // the frontend flaps between answering and timing out on a slow
            // compile, so this round repeated dozens of times a day without
            // ever reaching the kill threshold.
            logger.LogDebug(
                "[healthcheck] port {Port} silent ({Silent}/{Threshold}); re-probing before kill",
                FrontendPort, session.ConsecutiveSilentProbes, FrontendReconcile.SilentProbeThreshold);

            // A silent frontend is not a failed attempt, so the spawn backoff
            // must not grow because of it - the next probe either clears the
            // streak or proves the hang.
            session.ConsecutiveFailures = 0;
            return StartupPollInterval;
        }

        // [healthcheck] Once the streak proves a hang, announce the pending
        // kill+restart so `pnpm dev` recovery is visible in backend logs.
        if (action == FrontendAction.Restart)
        {
            logger.LogInformation(
                "[healthcheck] port {Port} silent ({Silent}/{Threshold}); killing and restarting pnpm dev",
                FrontendPort, session.ConsecutiveSilentProbes, FrontendReconcile.SilentProbeThreshold);
        }

        // Our own child is still running: never spawn a competitor, whatever
        // the decision was. The grace period bounds how long such a child is
        // spared the kill, but this bound is not a timeout - it lasts exactly
        // as long as the child does. Without it a slow compile that outlived
        // the grace period got a second pnpm spawned next to it, which is the
        // EADDRINUSE race this whole loop exists to avoid.
        var childAlive = home.IsAlive;
        if (childAlive && action == FrontendAction.Start)
            action = FrontendAction.None;

        if (action == FrontendAction.None)
        {
            // Only a healthy round clears the backoff. A round left alone only
            // because our own spawn is still coming up is not evidence of
            // health, and resetting there would let a crashing spawn retry at
            // full speed forever. A round where the frontend answers - our own
            // spawn or not - is the healthy case, and it must reset: without
            // this, the counter climbed for the whole life of a correctly
            // working process and the next restart waited the 60s ceiling.
            if (listening && responding)
                session.ConsecutiveFailures = 0;
            else if (!childAlive)
                session.ConsecutiveFailures = 0;
        }
        else
        {
            await ApplyActionAsync(session, home, action, backendPort, logger, cancellationToken, hardRestart);
        }

        return NextDelay(session, home, action, starting);
    }

    /// <summary>
    /// True while a spawn of ours is running and still inside
    /// <see cref="StartupGracePeriod"/>. A spawn whose process already exited is
    /// not "starting" - that is a failed attempt, and the loop should retry it
    /// (with backoff) rather than wait out the grace period.
    /// </summary>
    /// <remarks>
    /// The grace period also ends as soon as the frontend answers a probe. It
    /// exists to cover the first compile, and a frontend that has already
    /// served once is not compiling for the first time any more - so a later
    /// silence is a hang and the healthcheck has to be able to act on it.
    /// Without this, a frontend that served and then wedged would stay
    /// untouchable for the whole grace window.
    /// </remarks>
    private static bool IsStarting(FrontendSession session, IFrontendProcessHome home)
    {
        if (!home.IsAlive || home.StartedAt is not { } startedAt)
            return false;

        if (session.RespondedSinceSpawn)
            return false;

        return DateTimeOffset.UtcNow - startedAt < StartupGracePeriod;
    }

    private static async Task ApplyActionAsync(
        FrontendSession session,
        IFrontendProcessHome home,
        FrontendAction action,
        int backendPort,
        ILogger logger,
        CancellationToken cancellationToken,
        bool hardRestart = false)
    {
        if (action == FrontendAction.Restart)
        {
            logger.LogInformation(
                "[healthcheck] port {Port} stayed silent for {Silent} probe(s); killing the hung frontend",
                FrontendPort, session.ConsecutiveSilentProbes);
        }

        // Kill our own spawn first, from the root. The socket belongs to a
        // deep grandchild of this tree, so killing the leaf leaves the pnpm
        // wrappers alive and the port still bound - which is how the respawn
        // turned into EADDRINUSE.
        home.Stop(logger);

        // Killing our tree is the planned path and normally releases 4427
        // right here. Looking for port owners after that only found nothing
        // and warned on every restart. Only a still-bound port needs the
        // netstat lookup; the wait below covers the rest.
        if (FrontendReconcile.IsPortOwnerKillNeeded(
                await DevModeDetector.IsPortListeningAsync(FrontendPort, cancellationToken: cancellationToken)))
        {
            await KillProcessTreeOnPortAsync(FrontendPort, logger);
        }
        else
        {
            logger.LogDebug(
                "[healthcheck] port {Port} released after killing our frontend tree; no port-owner kill needed",
                FrontendPort);
        }

        // Wait for the port before spawning, on both paths. A spawn into a
        // bound port is a guaranteed EADDRINUSE, so "the port looked free a
        // moment ago" is not good enough - the holder has to have released it.
        var freed = await WaitForPortFreeAsync(logger, cancellationToken);
        if (!freed)
        {
            // The port is still bound after the kill. Spawning into it is a
            // guaranteed EADDRINUSE, so abort this round instead and let the
            // next round retry - with a fresh streak so the hang is re-proven
            // rather than assumed.
            logger.LogWarning(
                "[healthcheck] port {Port} still bound after the kill; aborting the respawn and retrying next round",
                FrontendPort);

            // The spawn we just killed must not keep the session looking
            // "starting" for the rest of the grace period: every round in that
            // window resets the silent streak, so the hang would not be
            // re-detected until the grace period expires.
            session.RespondedSinceSpawn = false;
            session.ConsecutiveSilentProbes = 0;
            session.ConsecutiveFailures = 0;
            return;
        }

        session.ConsecutiveSilentProbes = 0;

        // A cancelled round must not spawn: StartFrontend runs on
        // CancellationToken.None, so it would start a real pnpm while the
        // process is shutting down.
        cancellationToken.ThrowIfCancellationRequested();

        if (hardRestart)
        {
            // The port is free and the old server is gone, so the cache can be
            // removed without racing a writer.
            home.ClearBuildCache(logger);
            session.ConsecutiveServerErrors = 0;
        }

        // A new spawn starts a fresh grace window: the previous one may have
        // answered, and that must not shield the new process from the startup
        // policy - the silent streak would otherwise kill it mid-compile.
        session.RespondedSinceSpawn = false;
        session.Prewarmed = false;
        home.Start(backendPort, logger);
        session.ConsecutiveFailures++;
    }

    /// <summary>
    /// Blocks until 4427 is released, so the replacement <c>next dev</c> does
    /// not race the process that was just killed into EADDRINUSE.
    /// Returns true when the port is free and it is safe to spawn, false
    /// when the holder survived the kill — in which case the caller must
    /// abort the spawn and retry later instead of spawning into a busy port.
    /// </summary>
    /// <remarks>
    /// Cancelling does not mean "stop waiting, carry on": the caller spawns the
    /// replacement next, and that spawn runs on <see cref="CancellationToken.None"/>.
    /// Swallowing the cancellation here would start a real <c>pnpm</c> during
    /// shutdown, so it is rethrown and the round ends instead.
    /// </remarks>
    private static async Task<bool> WaitForPortFreeAsync(ILogger logger, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + PortFreeTimeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (!await DevModeDetector.IsPortListeningAsync(FrontendPort, cancellationToken: cancellationToken))
                return true;

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
        }

        logger.LogWarning(
            "[healthcheck] port {Port} still bound {Timeout}s after the kill; will retry kill or abort spawn",
            FrontendPort, PortFreeTimeout.TotalSeconds);
        return false;
    }

    private static TimeSpan NextDelay(FrontendSession session, IFrontendProcessHome home, FrontendAction action, bool starting)
    {
        // Poll fast while our own spawn comes up, whatever the decision was.
        if (starting)
            return StartupPollInterval;

        if (action == FrontendAction.None)
            return HealthyPollInterval;

        // Still running but not finished starting: wait, do not spawn again.
        if (home.IsAlive)
            return StartupPollInterval;

        return FrontendReconcile.WithJitter(
            FrontendReconcile.RestartDelayAfter(session.ConsecutiveFailures));
    }

    /// <summary>
    /// Requests <c>/</c> from the frontend dev server. Deliberately not an
    /// <c>/api/*</c> path: next.config.ts rewrites <c>/api/:path*</c> to the
    /// backend, so probing there would measure the backend's health and make
    /// this loop restart the frontend indefinitely whenever the backend is the
    /// thing that is unwell.
    /// </summary>
    /// <remarks>
    /// Any answer counts as alive, not just a success status: <c>/</c> is a 307
    /// and a route with a compile error answers 500, and both prove the server
    /// is alive and serving. The status code is returned rather than a bool so
    /// the hard-restart rule (§3.8) can tell a persistent 5xx from silence
    /// without changing what counts as "responding".
    /// </remarks>
    private static async Task<int?> ProbeStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await HttpClient.GetAsync($"http://127.0.0.1:{FrontendPort}/", cancellationToken);
            return (int)response.StatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Probe failure is expected control flow (frontend down/starting); caller treats null as "not responding".
            return null;
        }
    }

    /// <summary>
    /// A second client for the warm-up request: the probe client refuses
    /// redirects and times out in seconds, while compiling /dashboard can take
    /// minutes on a cold cache.
    /// </summary>
    private static readonly HttpClient PrewarmClient = new() { Timeout = TimeSpan.FromMinutes(3) };

    /// <summary>
    /// Requests the entry route once so Next.js compiles it before a person
    /// opens the dashboard. Fire-and-forget: the loop must stay free to probe,
    /// and a failed warm-up only means the first visit compiles it instead.
    /// </summary>
    private static async Task PrewarmAsync(ILogger logger)
    {
        try
        {
            logger.LogInformation("[prewarm] compiling the dashboard entry route in the background");
            using var response = await PrewarmClient.GetAsync($"http://127.0.0.1:{FrontendPort}/dashboard");
            logger.LogInformation("[prewarm] /dashboard answered {Status}", (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[prewarm] /dashboard did not answer; the first visit will compile it");
        }
    }

    private static async Task KillProcessTreeOnPortAsync(int port, ILogger logger)
    {
        try
        {
            var pids = await GetPidsListeningOnPortAsync(port, logger);
            if (pids.Count == 0)
            {
                logger.LogDebug(
                    "[healthcheck] netstat named no owner PID for port {Port}; the holder may have exited between the probe and the kill",
                    port);
                return;
            }

            logger.LogInformation(
                "port {Port} was already taken before spawn; clearing {Count} stale processes",
                port, pids.Count);

            foreach (var pid in pids)
            {
                try
                {
                    var p = System.Diagnostics.Process.GetProcessById(pid);
                    logger.LogInformation(
                        "killing pid={Pid} ({Name}) listening on port {Port}",
                        pid, p.ProcessName, port);
                    p.Kill(entireProcessTree: true);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "failed to kill pid={Pid}", pid);
                }
            }

            System.Threading.Thread.Sleep(500);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "failed to clear port {Port}", port);
        }
    }

    private static async Task<HashSet<int>> GetPidsListeningOnPortAsync(int port, ILogger logger)
    {
        var pids = new HashSet<int>();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var result = await CliWrap.Cli.Wrap("netstat")
                .WithArguments(["-ano", "-p", "TCP"])
                .ExecuteBufferedAsync(timeout.Token);

            foreach (var line in result.StandardOutput.Split('\n'))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("TCP", StringComparison.Ordinal)) continue;
                var parts = Regex.Split(trimmed, @"\s+");
                if (parts.Length < 4) continue;
                var local = parts[1];
                var localPort = local.Split(':').Last();
                if (!int.TryParse(localPort, out var lp) || lp != port) continue;
                // PID is always last: LISTENING lines have 5 parts, but a bound
                // line without a state (blank state) has only 4 parts, and a
                // half-dead holder shows up as ESTABLISHED/CLOSE_WAIT/TIME_WAIT
                // on 4427. Matching only LISTENING missed exactly the stuck
                // process we most need to kill, so match any local endpoint.
                if (int.TryParse(parts[^1], out var pid) && pid > 0 && pid != Environment.ProcessId) pids.Add(pid);
            }
        }
        catch (Exception ex)
        {
            // A timed-out netstat surfaces as an exception from CliWrap; either way, port owners are unknown this round.
            logger.LogWarning(ex, "netstat query failed for port {Port}; port owners unknown this round", port);
        }

        return pids;
    }
}