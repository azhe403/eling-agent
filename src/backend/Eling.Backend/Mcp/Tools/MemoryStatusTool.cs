using System.ComponentModel;
using Eling.Backend.Dtos;
using Eling.Core;
using Eling.Core.Memory;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// MCP tool that changes only the lifecycle status of a memory. It has no
/// content, type or tags parameter on purpose, so it can never edit a memory.
/// </summary>
[McpServerToolType]
public sealed class MemoryStatusTool
{
    private const int MaxBatchIds = 50;

    private static readonly string[] LookupOrder = ["project-local", "project", "global"];

    private readonly IScopedMemoryService _scopedMemoryService;
    private readonly IMemoryChangeNotifier _memoryChangeNotifier;
    private readonly ILogger<MemoryStatusTool>? _logger;

    public MemoryStatusTool(
        IScopedMemoryService scopedMemoryService,
        ILogger<MemoryStatusTool>? logger = null,
        IMemoryChangeNotifier? memoryChangeNotifier = null)
    {
        _scopedMemoryService = scopedMemoryService;
        _logger = logger;
        _memoryChangeNotifier = memoryChangeNotifier ?? NullMemoryChangeNotifier.Instance;
    }

    [McpServerTool(Name = "memory_set_status"), Description("Change only the status of one or more memories; content, type and tags are never touched. 'superseded' marks a memory that newer guidance fully replaces, 'archived' retires one that is no longer needed, and both leave recall while staying stored; 'active' brings a memory back into recall. Prefer this over memory_delete for an outdated memory. To merge memories that still hold valid details, use memory_maintenance with 'consolidate' instead. Provide 'id' for one memory or 'ids' for a batch (max 50), not both. Returns a result per id with the previous status and the scope it was found in.")]
    public async Task<MemoryStatusResponse> SetStatusAsync(
        [Description("The new status: active, superseded, or archived.")] string status,
        [Description("The ULID of the memory. Use 'ids' for a batch.")] string? id = null,
        [Description("Batch: the ULIDs to change (max 50). Provide this OR 'id', not both. Malformed or missing ids are reported per id in the result.")] IReadOnlyList<string>? ids = null,
        [Description("Optional scope to look in: project, project-local, or global. When omitted, each id is looked up in project-local, then project, then global.")] string? scope = null,
        [Description("Optional logical name of an ancestor project that holds the memory (e.g. the parent .eling). Works without an own .eling in this workspace; never creates a scope. Do not call memory_init_project just to write to a parent.")] string? project = null)
    {
        try
        {
            var target = ParseStatus(status);
            var requestedIds = ResolveIds(id, ids);
            var scopes = ResolveScopes(scope, project);
            var ancestorRoot = string.IsNullOrWhiteSpace(project)
                ? null
                : _scopedMemoryService.ResolveAncestorProjectRoot(project);

            var results = new List<MemoryStatusItem>(requestedIds.Count);
            foreach (var requestedId in requestedIds)
            {
                results.Add(await SetOneAsync(requestedId, target, scopes, ancestorRoot));
            }

            var changedCount = results.Count(item => item.Changed);
            if (changedCount > 0)
            {
                await _memoryChangeNotifier.NotifyAsync("coordinator");
            }

            _logger?.LogInformation("Set status '{Status}' on {Changed} of {Total} memories", target, changedCount, results.Count);
            return new MemoryStatusResponse
            {
                RequestedStatus = target.ToString(),
                ChangedCount = changedCount,
                Results = results,
            };
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_set_status threw an exception (status={Status}, id={Id}, ids={IdCount}, scope={Scope})", status, id, ids?.Count, scope);
            throw;
        }
    }

    private async Task<MemoryStatusItem> SetOneAsync(
        string rawId,
        MemoryStatus target,
        IReadOnlyList<string> scopes,
        string? ancestorRoot)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rawId))
            {
                return new MemoryStatusItem { Id = rawId ?? string.Empty, Error = "Id cannot be empty." };
            }

            var memoryId = MemoryId.Parse(rawId);
            var found = await FindAsync(memoryId, scopes, ancestorRoot);
            if (found is null)
            {
                return new MemoryStatusItem
                {
                    Id = rawId,
                    Error = ancestorRoot is null
                        ? $"Not found in {string.Join(", ", scopes)}. Pass 'project' when an ancestor project holds it."
                        : "Not found in the requested project.",
                };
            }

            var previous = found.Memory.Status;
            var scopeName = ScopeName(found.Scope);

            // Writing an unchanged status would only bump UpdatedAt, which makes
            // an old memory look newer than the guidance that replaced it.
            if (previous != target)
            {
                var reference = new MemoryReference(memoryId, found.Scope, found.ProjectRoot);
                var updated = await _scopedMemoryService.UpdateAsync(reference, status: target);
                if (updated is null)
                {
                    return new MemoryStatusItem { Id = rawId, Scope = scopeName, Error = "The memory was removed before its status could be changed." };
                }
            }

            return new MemoryStatusItem
            {
                Id = rawId,
                Changed = previous != target,
                PreviousStatus = previous.ToString(),
                Status = target.ToString(),
                Scope = scopeName,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One failing id must not hide which of the others already changed.
            _logger?.LogWarning(ex, "memory_set_status failed for memory {MemoryId}", rawId);
            return new MemoryStatusItem { Id = rawId, Error = ex.Message };
        }
    }

    private async Task<ScopedMemory?> FindAsync(MemoryId memoryId, IReadOnlyList<string> scopes, string? ancestorRoot)
    {
        if (ancestorRoot is not null)
        {
            return await _scopedMemoryService.GetByIdAsync(MemoryReference.ForProject(memoryId, ancestorRoot));
        }

        foreach (var scope in scopes)
        {
            var found = await _scopedMemoryService.GetByIdAsync(memoryId, scope);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static MemoryStatus ParseStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "active" => MemoryStatus.Active,
        "superseded" => MemoryStatus.Superseded,
        "archived" => MemoryStatus.Archived,
        _ => throw new ArgumentException($"Invalid status '{status}'. Valid: active, superseded, archived.", nameof(status)),
    };

    private static IReadOnlyList<string> ResolveIds(string? id, IReadOnlyList<string>? ids)
    {
        var hasId = !string.IsNullOrWhiteSpace(id);
        var hasIds = ids is { Count: > 0 };
        if (hasId == hasIds)
        {
            throw new ArgumentException(hasId ? "Provide 'id' or 'ids', not both." : "Provide 'id' or 'ids'.", nameof(id));
        }

        if (hasId)
        {
            return [id!];
        }

        if (ids!.Count > MaxBatchIds)
        {
            throw new ArgumentException($"At most {MaxBatchIds} ids per call. {ids.Count} supplied.", nameof(ids));
        }

        return ids;
    }

    private static IReadOnlyList<string> ResolveScopes(string? scope, string? project)
    {
        if (string.IsNullOrWhiteSpace(scope))
        {
            return LookupOrder;
        }

        var normalized = scope.Trim().ToLowerInvariant();
        if (!LookupOrder.Contains(normalized))
        {
            throw new ArgumentException($"Invalid scope '{scope}'. Valid: project, project-local, global.", nameof(scope));
        }

        if (!string.IsNullOrWhiteSpace(project) && normalized != "project")
        {
            throw new ArgumentException($"'project' targets an ancestor project and cannot be combined with scope '{normalized}'.", nameof(scope));
        }

        return [normalized];
    }

    private static string ScopeName(MemoryScopeKind scope) => scope switch
    {
        MemoryScopeKind.Global => "global",
        MemoryScopeKind.ProjectLocal => "project-local",
        _ => "project",
    };
}
