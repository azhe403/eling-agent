using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Eling.Backend.Apiker;
using Eling.Backend.Mcp;
using Eling.Core;
using Eling.Core.Audit.Storage;
using Eling.Core.Logging;
using Eling.Backend.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
// Aliased: `ILogger` is ambiguous with Microsoft.Extensions.Logging.ILogger
// once Serilog is imported unqualified, and this file logs through both.
using SerilogLog = Serilog.Log;

namespace Eling.Backend.Bootstrap;

public static class HttpLoop
{
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    public static async Task<int> RunAsync(
        AppServices shared,
        ProjectContext context,
        int dashboardPort,
        bool isDevMode,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken
    )
    {
        var logger = loggerFactory.CreateLogger("Eling.Backend.HttpLoop");
        var leaseStore = new DashboardOwnerLeaseStore(
            DashboardOwnerLeaseStore.DefaultFilePath,
            logger: loggerFactory.CreateLogger<DashboardOwnerLeaseStore>());
        // The store persists whole seconds, so it takes the resolver's raw
        // milliseconds and divides by 1000 itself.
        var ttlMilliseconds = (int)DashboardPort.ResolveLeaseTtl().TotalMilliseconds;
        var heartbeatInterval = DashboardPort.ResolveLeaseHeartbeat();
        var pollInterval = DashboardPort.ResolveLeasePoll();
        var attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            attempt++;
            DashboardOwnerLease? lease;
            try
            {
                ProcessStartTime.TryGetUtcTicks(out var startTicks);
                lease = await leaseStore.TryAcquireAsync(
                    dashboardPort, Environment.ProcessId, startTicks, ttlMilliseconds, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to acquire the dashboard owner lease on port {Port}; retrying", dashboardPort);
                await DelayWithJitterAsync(cancellationToken, logger);
                continue;
            }

            if (lease is null)
            {
                // A peer never probes the port and never builds an app. Ownership
                // changes only when the lease file is free and a fresh acquire wins.
                await WaitForLeaseAsync(dashboardPort, pollInterval, logger, leaseStore, cancellationToken);
                continue;
            }

            // This token ends owner mode on heartbeat loss as well as on shutdown.
            using var ownerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Start the heartbeat before any slow startup work so a dead owner's
            // lease cannot outlive the hard grace while the audit index rebuilds.
            var heartbeat = RunHeartbeatAsync(leaseStore, lease, ownerCts, heartbeatInterval, logger);
            WebApplication? app = null;
            var retryWithJitter = false;
            try
            {
                logger.LogInformation(
                    "HTTP host attempt #{Attempt}: OWNER, binding Kestrel to 127.0.0.1:{Port} (lease {LeaseId})",
                    attempt, dashboardPort, lease.LeaseId);

                app = BuildWebApplication(
                    shared, context, dashboardPort, isDevMode, loggerFactory,
                    ownerMode: true, enableUpdateCheck: true);

                // The audit index is a rebuildable cache over the JSONL files. Rebuild
                // on every owner startup so a stale, partial, or deleted index
                // self-heals from the canonical store (design 6.3). Cheap for
                // realistic store sizes and idempotent.
                try
                {
                    var auditIndex = app.Services.GetRequiredService<IAuditIndex>();
                    // Test-only hook: holds the owner in startup after the
                    // heartbeat has started, so a lifecycle test can prove a
                    // slow rebuild cannot outlive the lease TTL.
                    var slowAuditMsRaw = Environment.GetEnvironmentVariable("ELING_TEST_SLOW_AUDIT_MS");
                    if (int.TryParse(slowAuditMsRaw, out var slowAuditMs) && slowAuditMs > 0)
                    {
                        logger.LogInformation(
                            "Audit rebuild delayed by {Ms}ms for lifecycle testing", slowAuditMs);
                        try
                        {
                            await Task.Delay(slowAuditMs, cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            logger.LogDebug("Slow-audit test delay cancelled during startup");
                        }
                    }

                    await auditIndex.RebuildAsync(cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Audit index rebuild failed on startup; continuing with existing cache.");
                }

                if (isDevMode)
                {
                    var feLogger = loggerFactory.CreateLogger("Eling.Backend.FrontendDev");
                    TrySpawnPnpmFrontend(context, dashboardPort, feLogger, app.Services, cancellationToken);
                }

                // A shutdown OR a heartbeat loss during startup must not bind
                // Kestrel. ownerCts is linked to the host token, so this covers
                // both without entering RunAsync with an already-cancelled token.
                ownerCts.Token.ThrowIfCancellationRequested();

                await app.RunAsync(ownerCts.Token);
                logger.LogInformation("HTTP host shut down cleanly on attempt #{Attempt}", attempt);
                if (!cancellationToken.IsCancellationRequested)
                {
                    // Heartbeat loss or an unexpected host exit: the finally below
                    // releases the lease before the loop tries to acquire again.
                    logger.LogInformation(
                        "Owner mode ended on attempt #{Attempt}; releasing the lease before retrying",
                        attempt);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                logger.LogWarning(
                    "Port {Port} occupied (attempt #{Attempt}); checking for peer or zombie",
                    dashboardPort, attempt);

                var clearedZombie = await ZombieProcessCleaner.TryClearZombieOnPortAsync(dashboardPort, logger, cancellationToken);
                if (clearedZombie)
                {
                    logger.LogInformation(
                        "[ZombieRecovery] Port {Port} reclaimed from zombie process(es); promoting current backend (PID {CurrentPid}) to owner",
                        dashboardPort, Environment.ProcessId);
                    continue;
                }

                // No port probe: throttle the bind-failure retry with jitter
                // after the lease has been released in the finally below.
                retryWithJitter = true;
            }
            catch (IOException ex) when (BindFailure.IsAddressInUse(ex))
            {
                logger.LogWarning(
                    "Port {Port} bound by peer (attempt #{Attempt}, IOException): {Message}",
                    dashboardPort, attempt, ex.Message);

                var clearedZombie = await ZombieProcessCleaner.TryClearZombieOnPortAsync(dashboardPort, logger, cancellationToken);
                if (clearedZombie)
                {
                    logger.LogInformation(
                        "[ZombieRecovery] Port {Port} reclaimed from zombie process(es); promoting current backend (PID {CurrentPid}) to owner",
                        dashboardPort, Environment.ProcessId);
                    continue;
                }

                // No port probe: throttle the bind-failure retry with jitter
                // after the lease has been released in the finally below.
                retryWithJitter = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (OperationCanceledException) when (ownerCts.IsCancellationRequested)
            {
                // The heartbeat revoked our lease (or the host stopped itself).
                // This is an orderly owner exit, not a crash.
                logger.LogInformation(
                    "Owner mode stopped on attempt #{Attempt}; releasing the lease before retrying",
                    attempt);
            }
            catch (Exception ex) when (IsDeterministicStartupFailure(ex))
            {
                // The same failure on every attempt (a missing registration or
                // a bad service descriptor): exit and let the caller stop the
                // host instead of hiding it under a jitter retry loop.
                logger.LogError(ex,
                    "HTTP host startup failed on a deterministic dependency injection error (attempt #{Attempt}); not retrying",
                    attempt);
                return 1;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "HTTP host crashed on attempt #{Attempt}; retrying after jitter", attempt);
                retryWithJitter = true;
            }
            finally
            {
                // Every owner exit releases the lease before any wait or retry.
                ownerCts.Cancel();
                try
                {
                    await heartbeat;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Owner heartbeat task failed during teardown");
                }

                try
                {
                    var released = await leaseStore.ReleaseAsync(
                        lease.LeaseId, Environment.ProcessId, CancellationToken.None);
                    logger.LogDebug(
                        "Dashboard owner lease {LeaseId} on port {Port} released: {Released}",
                        lease.LeaseId, dashboardPort, released);
                }
                catch (Exception ex)
                {
                    // The store can time out on its mutex gate or fail on file I/O.
                    // Teardown must still dispose the app and return to peer wait:
                    // the store's hard-grace sweep self-heals an unreleased lease.
                    logger.LogWarning(ex,
                        "Failed to release dashboard owner lease {LeaseId} on port {Port}; hard-grace sweep will reclaim it",
                        lease.LeaseId, dashboardPort);
                }

                if (app is not null)
                {
                    try
                    {
                        await app.DisposeAsync();
                    }
                    catch (Exception ex)
                    {
                        // Best-effort teardown on the restart path; loop continues regardless.
                        logger.LogDebug(ex, "WebApplication dispose failed during HTTP host restart");
                    }
                }
            }

            if (cancellationToken.IsCancellationRequested) return 0;

            if (retryWithJitter)
            {
                await DelayWithJitterAsync(cancellationToken, logger);
            }

            // A failed bind (and every other owner exit) releases the lease in
            // the finally above. The peer wait below follows lease state, not
            // port availability: ownership is decided only by a fresh acquire.
            await WaitForLeaseAsync(dashboardPort, pollInterval, logger, leaseStore, cancellationToken);
        }

        return 0;
    }

    public static WebApplication BuildWebApplication(
        AppServices shared,
        ProjectContext context,
        int dashboardPort,
        bool isDevMode,
        ILoggerFactory loggerFactory,
        bool ownerMode = true,
        bool enableUpdateCheck = false
    )
    {
        // Ownership comes from the caller's lease decision, never from a
        // loopback listener probe: the port can be held by a foreign process.
        // The default is owner so in-process test apps (which never acquire a
        // lease) still get Kestrel and the dashboard routes; RunAsync and other
        // production callers pass the flag explicitly.
        var options = new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = ownerMode
                ? Path.Combine(AppContext.BaseDirectory, "eling-dashboard-ui")
                : AppContext.BaseDirectory
        };

        var builder = WebApplication.CreateBuilder(options);
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddEnvironmentVariables();

        if (!ownerMode)
        {
            builder.WebHost.ConfigureKestrel(_ =>
            {
            });
        }
        else
        {
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, dashboardPort);
                k.Listen(IPAddress.IPv6Loopback, dashboardPort);
            });
        }

        DashboardServices.Register(builder.Services, context, shared, ownerMode, dashboardPort);

        // The dashboard owner's own container records the same trail the MCP host
        // writes, so an entry never depends on which container happened to serve
        // the operation (design §8). See AddElingAuditTrail for why this is not
        // part of AddElingCoreServices. TestAppBuilder sets ELING_DATA_DIR, so a
        // test host's copy lands in its isolated data directory.
        builder.Services.AddElingAuditTrail();

        // The periodic pump runs only on the production owner: test hosts build
        // through this same path and must never start network background work.
        if (ownerMode && enableUpdateCheck)
        {
            builder.Services.AddHostedService<UpdateCheckerService>();
        }

        if (ownerMode)
        {
            builder.Services.AddHostedService<ApikerImportScheduler>();
        }

        // The OpenAPI document describes the dashboard's routes, so only the
        // owner publishes it. A peer maps no routes and never answers /openapi.
        if (ownerMode)
        {
            builder.Services.AddOpenApi();
        }

        var app = builder.Build();

        // Ground truth for the [env:] field the enricher stamps on every line.
        // The enricher re-implements the host's precedence rule; logging the
        // host's own resolved name next to it makes a divergence visible instead
        // of letting the log quietly report an environment the host disagrees
        // with. Read from the built app, not the env vars, so this is the value
        // the web stack actually runs under.
        SerilogLog.Information(
            "ASP.NET environment: {HostEnvironment} (enricher reports {EnrichedEnvironment})",
            app.Environment.EnvironmentName,
            AspNetEnvironmentEnricher.Resolve(
                Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
                Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")));

        if (ownerMode)
        {
            DashboardRoutes.Map(app);
        }

        return app;
    }

    private static async Task RunHeartbeatAsync(
        DashboardOwnerLeaseStore store,
        DashboardOwnerLease lease,
        CancellationTokenSource ownerCts,
        TimeSpan interval,
        ILogger logger)
    {
        var token = ownerCts.Token;
        var ttl = TimeSpan.FromSeconds(lease.TtlSeconds);
        var lastRenewed = Stopwatch.GetTimestamp();
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(interval, token);
                bool renewed;
                try
                {
                    renewed = await store.HeartbeatAsync(
                        lease.LeaseId, lease.ProcessId, lease.ProcessStartTicks, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A transient failure (lease gate timeout, file in use) does not
                    // mean the lease is lost: the record is still ours until its TTL
                    // passes. Keep owner mode while the next attempt can still land
                    // inside the TTL; give up only when that budget is spent.
                    if (Stopwatch.GetElapsedTime(lastRenewed) + interval < ttl)
                    {
                        logger.LogInformation(
                            ex,
                            "Dashboard owner heartbeat for lease {LeaseId} failed transiently; retrying within the TTL",
                            lease.LeaseId);
                        continue;
                    }

                    logger.LogWarning(ex, "Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode", lease.LeaseId);
                    ownerCts.Cancel();
                    return;
                }

                if (!renewed)
                {
                    logger.LogWarning(
                        "Dashboard owner lease {LeaseId} on port {Port} was not renewed; stopping owner mode",
                        lease.LeaseId, lease.Port);
                    ownerCts.Cancel();
                    return;
                }

                lastRenewed = Stopwatch.GetTimestamp();
                logger.LogDebug("Dashboard owner lease {LeaseId} renewed", lease.LeaseId);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logger.LogDebug("Dashboard owner heartbeat stopped for lease {LeaseId}", lease.LeaseId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode", lease.LeaseId);
            ownerCts.Cancel();
        }
    }

    private static Task WaitForLeaseAsync(
        int port,
        TimeSpan poll,
        ILogger logger,
        DashboardOwnerLeaseStore store,
        CancellationToken ct)
        => WaitForLeaseCoreAsync(port, poll, TimeSpan.FromMinutes(5), logger, store, ct);

    private static async Task WaitForLeaseCoreAsync(
        int port,
        TimeSpan poll,
        TimeSpan reportEvery,
        ILogger logger,
        DashboardOwnerLeaseStore store,
        CancellationToken ct)
    {
        var nextWarnAt = reportEvery;
        var waited = TimeSpan.Zero;

        while (!ct.IsCancellationRequested)
        {
            DashboardOwnerLease? lease = null;
            var readFailed = false;
            try
            {
                // ReadAsync sweeps stale and hard-grace-expired records under the
                // store mutex, so a gone owner frees the port for a fresh acquire.
                lease = await store.ReadAsync(port, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // An unreadable lease is NOT a free lease: only a successful read
                // may release us back into the acquire loop.
                readFailed = true;
                logger.LogDebug(ex, "Could not read the dashboard owner lease on port {Port}; retrying", port);
            }

            if (!readFailed && lease is null)
            {
                logger.LogDebug("Dashboard owner lease on port {Port} is free; re-entering the acquire loop", port);
                return;
            }

            if (readFailed)
            {
                logger.LogDebug("Lease read on port {Port} failed; staying in the peer wait loop", port);
            }
            else if (waited >= nextWarnAt)
            {
                // Waiting behind a live owner is a follower's normal state; the
                // periodic reminder is information, not a warning.
                logger.LogInformation(
                    "Still waiting for the dashboard owner lease on port {Port} (holder PID {Pid}, lease {LeaseId}) after {Waited}",
                    port, lease!.ProcessId, lease!.LeaseId, waited);
                nextWarnAt += reportEvery;
            }
            else
            {
                logger.LogDebug(
                    "Waiting for the dashboard owner lease on port {Port} (holder PID {Pid}, lease {LeaseId}); next poll in {PollMs}ms",
                    port, lease!.ProcessId, lease!.LeaseId, (int)poll.TotalMilliseconds);
            }

            try
            {
                await Task.Delay(poll, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }

            waited += poll;
        }
    }

    private static async Task DelayWithJitterAsync(CancellationToken cancellationToken, ILogger? logger = null)
    {
        var jitter = Random.Shared.NextDouble();
        var delay = MinRetryDelay + (MaxRetryDelay - MinRetryDelay) * jitter;
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            logger?.LogDebug("Host retry delay cancelled (shutdown)");
        }
    }

    /// <summary>
    /// A startup failure no retry can fix: the service provider cannot be
    /// built because a registration is missing or a descriptor is invalid.
    /// Retrying with jitter only buries the real error in the log.
    /// </summary>
    internal static bool IsDeterministicStartupFailure(Exception exception)
    {
        var pending = new Stack<Exception>();
        pending.Push(exception);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions) pending.Push(inner);
                continue;
            }

            if (current is InvalidOperationException && IsDiValidationMessage(current.Message)) return true;
            if (current.InnerException is not null) pending.Push(current.InnerException);
        }

        return false;
    }

    // The text ASP.NET Core uses when the service provider cannot be built.
    private static bool IsDiValidationMessage(string message) =>
        message.Contains("Some services are not able to construct", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Unable to resolve service", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Error while validating the service descriptor", StringComparison.OrdinalIgnoreCase);

    internal static void TrySpawnPnpmFrontend(
        ProjectContext context,
        int backendPort,
        ILogger logger,
        IServiceProvider services,
        CancellationToken cancellationToken = default
    )
        => FrontendDevSpawner.TrySpawn(context, backendPort, logger, services, cancellationToken);
}
