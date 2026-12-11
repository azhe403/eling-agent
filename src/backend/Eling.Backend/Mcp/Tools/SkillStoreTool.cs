using System.ComponentModel;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Store;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// MCP tool for the skill store: fetches the configured remote repositories
/// into their cache, then rescans the skill index so their skills become
/// searchable. Read-only against the remotes; a failed repository keeps its
/// previous snapshot.
/// </summary>
[McpServerToolType]
public sealed class SkillStoreTool
{
    private readonly ISkillStoreService _skillStore;
    private readonly ISkillCatalogScanner _skillScanner;
    private readonly ILogger<SkillStoreTool>? _logger;

    public SkillStoreTool(
        ISkillStoreService store,
        ISkillCatalogScanner scanner,
        ILogger<SkillStoreTool>? logger = null)
    {
        _skillStore = store ?? throw new ArgumentNullException(nameof(store));
        _skillScanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _logger = logger;
    }

    [McpServerTool(Name = "skill_store_sync"), Description("Fetch the configured skill-store repositories (the user's list in the dashboard Store section) into their local cache and rescan the skill index. Returns { refreshed, failed, errors }: how many repositories were fetched, how many failed, and one error line per failure. Search never triggers network access - run this to refresh the store snapshot first. A failed repository keeps its previous snapshot.")]
    public async Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default)
    {
        var report = await _skillStore.SyncAsync(ct);
        var scan = await _skillScanner.ScanAsync();
        _logger?.LogInformation(
            "skill_store_sync: refreshed {Refreshed}, failed {Failed}; scan discovered {Discovered}, external {External}, failed {ScanFailed}",
            report.Refreshed,
            report.Failed,
            scan.Discovered,
            scan.External,
            scan.Failed);
        return report;
    }
}
