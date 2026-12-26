using Microsoft.Extensions.Hosting;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Removes, at startup, what a crashed backend could not.</summary>
public sealed class ClaudeTurnCleanupService(ClaudeTurnFileStore files, ILogger<ClaudeTurnCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Run(files.RemoveLeftovers, stoppingToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The leftovers of Claude Code turns could not be removed");
        }
    }
}
