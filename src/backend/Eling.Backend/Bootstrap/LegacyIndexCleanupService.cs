using Eling.Core.Scope;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Deletes the old docs and audit index databases once per owner startup. They
/// are rebuildable caches that now live in the indexes folder, so nothing is
/// lost; a database an older process still holds is skipped and retried on the
/// next start. It runs beside the server and never delays the port.
/// </summary>
public sealed class LegacyIndexCleanupService(ILogger<LegacyIndexCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // File work is synchronous: leave the startup path first.
        await Task.Yield();

        try
        {
            var result = LegacyIndexCleaner.CleanDefaults();
            if (result.DeletedFiles > 0 || result.LockedDatabases > 0)
            {
                logger.LogInformation(
                    "Legacy index cleanup removed {Files} files ({Megabytes} MB); {Locked} still in use by another process",
                    result.DeletedFiles,
                    result.FreedBytes / (1024 * 1024),
                    result.LockedDatabases);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Legacy index cleanup failed; the old databases stay until the next start.");
        }
    }
}
