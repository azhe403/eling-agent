using Eling.Core.Audit.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Refreshes the audit index from the JSONL files once per owner startup. The
/// index is a rebuildable cache, so it runs beside the server: the port never
/// waits for it, and a failed refresh leaves the previous cache in place.
/// </summary>
public sealed class AuditIndexRebuildService(
    IServiceProvider services,
    ILogger<AuditIndexRebuildService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // SQLite work is synchronous underneath: leave the startup path first.
        await Task.Yield();

        try
        {
            // Test-only hook: a slow rebuild lets a lifecycle test prove neither
            // the lease nor the port depends on it.
            var slowAuditMsRaw = Environment.GetEnvironmentVariable("ELING_TEST_SLOW_AUDIT_MS");
            if (int.TryParse(slowAuditMsRaw, out var slowAuditMs) && slowAuditMs > 0)
            {
                logger.LogInformation("Audit rebuild delayed by {Ms}ms for lifecycle testing", slowAuditMs);
                await Task.Delay(slowAuditMs, stoppingToken);
            }

            StartupStopwatch.Mark("audit-index-rebuild-started");
            await services.GetRequiredService<IAuditIndex>().RebuildAsync(stoppingToken);
            StartupStopwatch.Mark("audit-index-rebuilt");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug("Audit index rebuild stopped with the owner; the next start resumes it");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Audit index rebuild failed on startup; continuing with existing cache.");
        }
    }
}
