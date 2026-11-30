using Eling.Core.Apiker;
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
    private readonly Dictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly object _gateLock = new();

    public ApikerImportScheduler(
        JsonApikerStore apikerStore,
        ApikerConfigStore apikerConfigStore,
        ILogger<ApikerImportScheduler> logger)
    {
        _jsonApikerStore = apikerStore;
        _apikerConfigStore = apikerConfigStore;
        _logger = logger;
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

    private async Task RefreshOneAsync(ApikerSpecSource spec, CancellationToken ct)
    {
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

            var config = _apikerConfigStore.GetConfig();
            var applied = await ApikerImportService.RefreshAsync(latest, _jsonApikerStore, config);
            var now = DateTimeOffset.UtcNow;
            var next = now.AddMinutes(Math.Max(60, latest.IntervalMinutes ?? 60));
            _jsonApikerStore.Update(current => current with
            {
                SpecSources = current.SpecSources.Select(s => s.Id == spec.Id ? s with
                {
                    LastRunAt = now,
                    LastStatus = applied is null ? "error" : "ok",
                    LastError = applied is null ? "refresh failed (host rule, cap, or fetch error)" : null,
                    NextRunAt = next,
                    UpdatedAt = now,
                } : s).ToList(),
            });
        }
        finally
        {
            gate.Release();
        }
    }
}
