using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Store;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Eling.Backend;

/// <summary>
/// Periodic skill-store sync on the dashboard owner: every configured
/// repository that opted into auto-sync is fetched, the skill index is
/// rescanned, and the skills topic is broadcast so open dashboards refresh.
/// The interval comes from <c>ELING_SKILL_STORE_AUTOSYNC_MINUTES</c>
/// (default 30, 0 disables). A failing tick logs and retries on the next one;
/// it never takes the host down.
/// </summary>
public sealed class SkillStoreAutoSyncService : BackgroundService
{
    public const string IntervalMinutesEnvironmentVariable = "ELING_SKILL_STORE_AUTOSYNC_MINUTES";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(30);

    private readonly ISkillStoreService _skillStore;
    private readonly ISkillCatalogScanner _skillScanner;
    private readonly MemoryChangeBroadcaster _memoryBroadcaster;
    private readonly TimeSpan? _interval;
    private readonly ILogger<SkillStoreAutoSyncService>? _logger;

    public SkillStoreAutoSyncService(
        ISkillStoreService store,
        ISkillCatalogScanner scanner,
        MemoryChangeBroadcaster broadcaster,
        TimeSpan? interval = null,
        ILogger<SkillStoreAutoSyncService>? logger = null)
    {
        _skillStore = store ?? throw new ArgumentNullException(nameof(store));
        _skillScanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _memoryBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        _interval = interval ?? ResolveInterval();
        _logger = logger;
    }

    /// <summary>The configured interval, or null when auto-sync is disabled.</summary>
    public static TimeSpan? ResolveInterval()
    {
        var raw = Environment.GetEnvironmentVariable(IntervalMinutesEnvironmentVariable);
        if (int.TryParse(raw, out var minutes))
        {
            return minutes <= 0 ? null : TimeSpan.FromMinutes(minutes);
        }

        return DefaultInterval;
    }

    /// <summary>One auto-sync pass, exposed so tests can run it without a timer.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var report = await _skillStore.SyncAutoAsync(ct);
        if (report.Refreshed == 0 && report.Failed == 0)
        {
            return;
        }

        var scan = await _skillScanner.ScanAsync();
        await _memoryBroadcaster.NotifyAsync(SkillChangeTopics.Skills);
        _logger?.LogInformation(
            "Skill store auto-sync: refreshed {Refreshed}, failed {Failed}; scan indexed {External} external",
            report.Refreshed,
            report.Failed,
            scan.External);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_interval is not { } interval)
        {
            _logger?.LogInformation("Skill store auto-sync is disabled ({Variable}=0).", IntervalMinutesEnvironmentVariable);
            return;
        }

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await TickAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Skill store auto-sync tick failed; retrying on the next one.");
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            _logger?.LogDebug(ex, "Skill store auto-sync stopped (host shutting down).");
        }
    }
}
