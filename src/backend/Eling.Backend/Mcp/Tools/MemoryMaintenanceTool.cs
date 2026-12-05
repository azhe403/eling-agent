using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Core;
using Eling.Core.Memory;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class MemoryMaintenanceTool
{
    private readonly IMemoryMaintenanceService _maintenance;
    private readonly IScopedMemoryService? _scoped;
    private readonly ILogger<MemoryMaintenanceTool>? _logger;

    public MemoryMaintenanceTool(IMemoryMaintenanceService maintenance, ILogger<MemoryMaintenanceTool>? logger = null, IScopedMemoryService? scoped = null)
    {
        _maintenance = maintenance;
        _scoped = scoped;
        _logger = logger;
    }

    [McpServerTool(Name = "memory_maintenance"), Description("Run on-demand memory maintenance (dedup, fuzzy merge, cleanup, and export-to-skill). Default is dry-run mode.")]
    public async Task<string> RunMaintenanceAsync(
        [Description("Scope: project, project-local, global, or merged. Defaults to 'merged'.")] string scope = "merged",
        [Description("Detect only without applying changes. Defaults to true.")] bool dryRun = true,
        [Description("Array of operations to execute: 'dedup', 'merge', 'cleanup', 'reconcile', 'archive', 'exportSkill', 'consolidate'. Defaults to dedup, merge, cleanup, reconcile.")] string[]? operations = null,
        [Description("Array of finding keys approved for risky operations (merge, cleanup). Ignored when dryRun=true.")] string[]? approveFindingIds = null,
        [Description("Memory ids to archive. Naming an id IS the approval; the memory is marked Archived and leaves recall.")] string[]? archiveMemoryIds = null,
        [Description("Memory ids to export as a skill. The memory content becomes the skill body; the memory is archived afterward.")] string[]? exportSkillMemoryIds = null,
        [Description("Skill name for the exported skill. When omitted, derived from the memory content.")] string? exportSkillName = null,
        [Description("One-line description for the exported skill. When omitted, derived from the memory content.")] string? exportSkillDescription = null,
        [Description("Ids of overlapping memories you reviewed and want merged into one (needs consolidateContent). The oldest id survives and receives your text; the rest become Superseded and leave recall.")] string[]? consolidateMemoryIds = null,
        [Description("Your merged text for consolidateMemoryIds. Required; the server never writes merged prose itself.")] string? consolidateContent = null,
        [Description("Similarity threshold in [0, 1] for fuzzy duplicate detection. Defaults to 0.8.")] double similarityThreshold = 0.8,
        [Description("Cutoff in days for stale archived/superseded memories to delete. Defaults to 90.")] int staleDays = 90,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var maintenanceScope = scope?.Trim().ToLowerInvariant() switch
            {
                "project" => MaintenanceScope.Project,
                "project-local" or "local" => MaintenanceScope.ProjectLocal,
                "global" => MaintenanceScope.Global,
                _ => MaintenanceScope.Merged
            };

            var ops = new HashSet<MaintenanceOperation>();
            if (operations is null || operations.Length == 0)
            {
                ops.Add(MaintenanceOperation.Dedup);
                ops.Add(MaintenanceOperation.Merge);
                ops.Add(MaintenanceOperation.Cleanup);
                ops.Add(MaintenanceOperation.Reconcile);
            }
            else
            {
                foreach (var op in operations)
                {
                    if (Enum.TryParse<MaintenanceOperation>(op, ignoreCase: true, out var parsed))
                    {
                        ops.Add(parsed);
                    }
                }
            }

            var request = new MaintenanceRequest
            {
                Scope = maintenanceScope,
                DryRun = dryRun,
                Operations = ops,
                ApproveFindingIds = approveFindingIds is not null ? new HashSet<string>(approveFindingIds) : new(),
                ArchiveMemoryIds = archiveMemoryIds is not null ? new HashSet<string>(archiveMemoryIds) : new(),
                ExportSkillMemoryIds = exportSkillMemoryIds is not null ? new HashSet<string>(exportSkillMemoryIds) : new(),
                ExportSkillName = exportSkillName,
                ExportSkillDescription = exportSkillDescription,
                ConsolidateMemoryIds = consolidateMemoryIds is not null ? new HashSet<string>(consolidateMemoryIds) : new(),
                ConsolidateContent = consolidateContent,
                SimilarityThreshold = similarityThreshold,
                StaleDays = staleDays
            };

            _logger?.LogInformation("Running memory maintenance (scope={Scope}, dryRun={DryRun})", scope, dryRun);
            var report = await _maintenance.RunAsync(request, cancellationToken);
            if (!dryRun && _scoped is not null)
            {
                await _scoped.RebuildIndexAsync(scope);
                _logger?.LogInformation("Index rebuilt after maintenance (scope={Scope})", scope);
            }
            return JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Converters = { new JsonStringEnumConverter() }
            });
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_maintenance threw an exception (scope={Scope}, dryRun={DryRun})", scope, dryRun);
            throw;
        }
    }
}
