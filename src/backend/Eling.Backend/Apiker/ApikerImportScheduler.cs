using Eling.Core.Apiker;
using Eling.Core.Notifications;
using Microsoft.Extensions.Hosting;

namespace Eling.Backend.Apiker;

/// <summary>
/// Re-imports URL-sourced specs on their own schedule. One backend process owns
/// the timer; each source is guarded by a semaphore so a slow refresh cannot
/// overlap itself. Unattended refreshes obey host rules and response caps.
/// </summary>
public sealed class ApikerImportScheduler : BackgroundService
{
    private readonly JsonApikerStore _jsonApikerStore;
    private readonly ApikerConfigStore _apikerConfigStore;
    private readonly ILogger<ApikerImportScheduler> _logger;
    private readonly INotificationPublisher? _notificationPublisher;
    private readonly Dictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly object _gateLock = new();

    public ApikerImportScheduler(
        JsonApikerStore apikerStore,
        ApikerConfigStore apikerConfigStore,
        ILogger<ApikerImportScheduler> logger,
        INotificationPublisher? notifications = null)
    {
        _jsonApikerStore = apikerStore;
        _apikerConfigStore = apikerConfigStore;
        _logger = logger;
        _notificationPublisher = notifications;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshDueAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Apiker import scheduler tick failed");
            }
            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task RefreshDueAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var due = _jsonApikerStore.GetSnapshot().SpecSources
            .Where(s => s.Kind == "url" && s.ScheduleEnabled && s.NextRunAt <= now)
            .ToList();

        await Task.WhenAll(due.Select(s => RefreshOneAsync(s, ct)));
    }

    /// <summary>
    /// Longest wait a failing source can back off to. A dead endpoint should
    /// stop being retried every interval, but a recovered one must still be
    /// noticed within a working day.
    /// </summary>
    internal const int MaxBackoffMinutes = 6 * 60;

    /// <summary>
    /// The next slot for a source: its normal cadence while healthy, doubled
    /// per consecutive failure (capped), so a dead endpoint stops being
    /// retried on every tick.
    /// </summary>
    internal static DateTimeOffset ComputeNextRunAt(ApikerSpecSource source, DateTimeOffset now)
    {
        var baseMinutes = Math.Max(ApikerSchedule.MinimumIntervalMinutes,
            source.IntervalMinutes ?? ApikerSchedule.MinimumIntervalMinutes);
        var doublings = Math.Min(source.ConsecutiveFailures, 4);
        if (doublings == 0)
        {
            // Healthy: the configured cadence, never shortened by the backoff cap.
            return now.AddMinutes(baseMinutes);
        }

        // The cap is a ceiling on the backoff, not on the normal cadence: an
        // interval longer than it must not be pulled in by a failure.
        var minutes = Math.Min(
            baseMinutes * Math.Pow(2, doublings),
            Math.Max(baseMinutes, MaxBackoffMinutes));
        return now.AddMinutes(minutes);
    }

    private async Task RefreshOneAsync(ApikerSpecSource spec, CancellationToken ct)    {
        SemaphoreSlim gate;
        lock (_gateLock)
        {
            if (!_gates.TryGetValue(spec.Id, out gate!))
            {
                gate = new SemaphoreSlim(1, 1);
                _gates[spec.Id] = gate;
            }
        }
        await gate.WaitAsync(ct);
        try
        {
            var latest = _jsonApikerStore.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == spec.Id);
            if (latest is null || !latest.ScheduleEnabled || latest.NextRunAt > DateTimeOffset.UtcNow) return;

            var policy = ApikerHostPolicy.FromConfig(_apikerConfigStore.GetConfig());
            var result = await ApikerImportService.RefreshAsync(latest, _jsonApikerStore, policy, _logger, ct: ct);
            await PublishRefreshOutcomeAsync(_notificationPublisher, _logger, latest, result, ct);

            // Run status is recorded by the service; only the next slot is ours.
            _jsonApikerStore.Update(current => current with
            {
                SpecSources = current.SpecSources.Select(s => s.Id == spec.Id && s.ScheduleEnabled
                    ? s with { NextRunAt = ComputeNextRunAt(s, DateTimeOffset.UtcNow) }
                    : s).ToList(),
            });
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// One error entry per failing spec (upserted, so a retrying source stays a
    /// single entry) and a resolution when it recovers. Best-effort: a broken
    /// feed never fails the refresh it reports on.
    /// </summary>
    internal static async Task PublishRefreshOutcomeAsync(
        INotificationPublisher? notifications,
        ILogger logger,
        ApikerSpecSource spec,
        ApikerRefreshResult result,
        CancellationToken ct)
    {
        if (notifications is null) return;
        var targetId = "apiker_refresh:" + spec.Id;
        try
        {
            if (result.Spec is null)
            {
                await notifications.PublishAsync(new NotificationDraft(
                    "apiker_refresh_failed",
                    NotificationLevel.Error,
                    "Apiker spec refresh failed",
                    $"{spec.Title ?? spec.Id}: {result.Error ?? "unknown error"}",
                    "apiker-scheduler",
                    Link: "/dashboard/apiker",
                    TargetId: targetId,
                    DedupeKey: targetId), ct);
            }
            else
            {
                await notifications.ResolveAsync(
                    targetId, "Recovered: the spec refreshed successfully.", ct);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the Apiker refresh outcome.");
        }
    }
}
