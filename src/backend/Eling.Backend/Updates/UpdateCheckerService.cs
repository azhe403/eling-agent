using Eling.Core.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Periodic update-check pump: one jittered check shortly after startup, then
/// on the check interval. Disabled entirely via <c>ELING_DISABLE_UPDATE_CHECK</c>.
/// Registered only on the dashboard owner, so MCP-only peers never fetch.
/// </summary>
public sealed class UpdateCheckerService : BackgroundService
{
    private static readonly TimeSpan StartupJitterMax = TimeSpan.FromMinutes(10);

    private readonly IUpdateChecker _updateChecker;
    private readonly ILogger<UpdateCheckerService> _logger;
    private readonly INotificationPublisher? _notificationPublisher;

    public UpdateCheckerService(
        IUpdateChecker checker,
        ILogger<UpdateCheckerService> logger,
        INotificationPublisher? notifications = null)
    {
        ArgumentNullException.ThrowIfNull(checker);
        ArgumentNullException.ThrowIfNull(logger);

        _updateChecker = checker;
        _logger = logger;
        _notificationPublisher = notifications;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (UpdateChecker.IsDisabled())
        {
            _logger.LogInformation("Update checks are disabled via ELING_DISABLE_UPDATE_CHECK");
            return;
        }

        await DelayAsync(JitteredStartupDelay(), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var status = await _updateChecker.CheckNowAsync(stoppingToken);
                if (status.UpdateAvailable)
                {
                    _logger.LogInformation(
                        "Update available: {LatestVersion} (current {CurrentVersion})",
                        status.LatestVersion,
                        status.CurrentVersion);
                    await PublishUpdateAvailableAsync(_notificationPublisher, _logger, status, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
                _logger.LogDebug("Scheduled update check cancelled (shutdown)");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scheduled update check failed");
            }

            await DelayAsync(UpdateChecker.CheckInterval, stoppingToken);
        }
    }

    /// <summary>
    /// Upserts one feed entry per available update; the dedupe key keeps the
    /// periodic pump from burying the feed under identical entries. Best-effort:
    /// a broken feed never fails the check.
    /// </summary>
    internal static async Task PublishUpdateAvailableAsync(
        INotificationPublisher? notifications,
        ILogger logger,
        UpdateStatus status,
        CancellationToken ct)
    {
        if (notifications is null) return;
        try
        {
            await notifications.PublishAsync(new NotificationDraft(
                "update_available",
                NotificationLevel.Info,
                "Update available",
                $"Version {status.LatestVersion} is available (current {status.CurrentVersion}).",
                "update-checker",
                Link: "/dashboard/settings",
                TargetId: "update_available",
                DedupeKey: "update_available"), ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the update-available notification.");
        }
    }

    private static TimeSpan JitteredStartupDelay()
        => TimeSpan.FromMinutes(Random.Shared.NextDouble() * StartupJitterMax.TotalMinutes);

    private async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
            _logger.LogDebug("Update check delay cancelled (shutdown)");
        }
    }
}
