using System.ComponentModel;
using Eling.Backend.Dtos;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// MCP tools for the read-side of the memory store: get by id, list, search.
/// All scoped reads return provenance-bearing DTOs so clients can tell which
/// scope level (own project, an ancestor, or global) each memory lives in.
/// </summary>
[McpServerToolType]
public sealed class MemoryReadTool
{
    private readonly IMemoryService _memory;
    private readonly IScopedMemoryService? _scoped;
    private readonly ILogger<MemoryReadTool>? _logger;

    private bool HasScoped => _scoped is not null;

    public MemoryReadTool(IMemoryService memory, ILogger<MemoryReadTool>? logger = null)
    {
        _memory = memory;
        _logger = logger;
    }

    public MemoryReadTool(IScopedMemoryService scoped, ILogger<MemoryReadTool>? logger = null)
    {
        _scoped = scoped;
        _memory = scoped.ProjectService;
        _logger = logger;
    }

    public MemoryReadTool(IMemoryService memory, IScopedMemoryService scoped, ILogger<MemoryReadTool>? logger = null)
    {
        _memory = memory;
        _scoped = scoped;
        _logger = logger;
    }

    [McpServerTool(Name = "memory_get"), Description("Retrieve one or more memories by ID. Provide 'id' for a single memory or 'ids' for a batch (max 50), not both. Per-id failures in a batch are reported in the result, never thrown. Provide 'project' to target an existing ancestor scope; this works without an own .eling in this workspace and never creates a scope.")]
    public async Task<MemoryGetResult> GetByIdAsync(
        [Description("The ULID of the memory to retrieve. Use 'ids' for a batch.")] string? id = null,
        [Description("Scope: project, project-local, global, or merged. Defaults to 'project' — but saves now default to 'project-local', so pass scope explicitly or use 'merged' to reach memories regardless of tier.")] string scope = "project",
        [Description("Optional logical name of an ancestor project to target (e.g. the parent .eling). Works without an own .eling in this workspace; never creates a scope. Do not call memory_init_project just to write to a parent.")] string? project = null,
        [Description("Batch: the ULIDs to retrieve (max 50). Provide this OR 'id', not both. Malformed or missing ids are reported per id in the result.")] IReadOnlyList<string>? ids = null)
    {
        try
        {
            var hasId = !string.IsNullOrWhiteSpace(id);
            var hasIds = ids is { Count: > 0 };
            if (hasId && hasIds)
            {
                throw new ArgumentException("Provide 'id' or 'ids', not both.", nameof(id));
            }
            if (!hasId && !hasIds)
            {
                throw new ArgumentException("Provide 'id' or 'ids'.", nameof(id));
            }
            if (hasIds && ids!.Count > MaxBatchIds)
            {
                throw new ArgumentException($"At most {MaxBatchIds} ids per call. {ids.Count} supplied.", nameof(ids));
            }
            if (hasIds)
            {
                return new MemoryGetResult(null, await GetByIdsAsync(ids!, scope, project));
            }

            return new MemoryGetResult(await GetByIdSingleAsync(id!, scope, project), null);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_get threw an exception (id={Id}, scope={Scope}, project={Project}, ids={IdCount})", id, scope, project, ids?.Count);
            throw;
        }
    }

    private const int MaxBatchIds = 50;

    private async Task<MemoryBatchGetResponse> GetByIdsAsync(IReadOnlyList<string> ids, string scope, string? project)
    {
        var cache = new Dictionary<string, MemoryGetItem>(StringComparer.Ordinal);
        var results = new List<MemoryGetItem>(ids.Count);
        foreach (var raw in ids)
        {
            var key = raw ?? string.Empty;
            if (!cache.TryGetValue(key, out var item))
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    item = new MemoryGetItem(key, false, null, "Id cannot be empty.");
                }
                else
                {
                    try
                    {
                        var memoryId = MemoryId.Parse(key);
                        var memory = await GetByIdSingleAsync(memoryId.ToString(), scope, project);
                        item = new MemoryGetItem(key, memory is not null, memory, null);
                    }
                    catch (Exception ex) when (ex is ArgumentException or FormatException)
                    {
                        item = new MemoryGetItem(key, false, null, ex.Message);
                    }
                }

                cache[key] = item;
            }

            results.Add(item);
        }

        return new MemoryBatchGetResponse(
            results,
            results.Where(r => !r.Found && r.Error is null).Select(r => r.Id).ToList(),
            results.Where(r => r.Error is not null).Select(r => r.Id).ToList());
    }

    private async Task<ScopedMemoryDto?> GetByIdSingleAsync(string id, string scope, string? project)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                _logger?.LogWarning("memory_get failed: id is empty");
                throw new ArgumentException("Id cannot be empty.", nameof(id));
            }
            scope = (scope ?? "project").Trim();

            var memoryId = MemoryId.Parse(id);
            if (!string.IsNullOrWhiteSpace(project))
            {
                if (!HasScoped)
                {
                    throw new InvalidOperationException("Project targeting requires a scoped memory service.");
                }
                var targetRoot = _scoped!.ResolveAncestorProjectRoot(project);
                var targetReference = MemoryReference.ForProject(memoryId, targetRoot);
                var targetFound = await _scoped.GetByIdAsync(targetReference);
                _logger?.LogInformation("Retrieved memory '{Id}' from ancestor project '{Project}' (found: {Found})", id, project, targetFound is not null);
                return targetFound is null ? null : ScopedMemoryDto.From(targetFound.Memory, targetFound.Scope, targetFound.ProjectRoot);
            }
            if (HasScoped && scope.ToLowerInvariant() == "merged")
            {
                var localRoot = _scoped!.CanonicalRoot ?? _scoped.ProjectRoot;
                if (localRoot is not null)
                {
                    var localFound = await _scoped.GetByIdAsync(MemoryReference.ForProjectLocal(memoryId, localRoot));
                    if (localFound is not null)
                    {
                        _logger?.LogInformation("Retrieved memory '{Id}' merged (found in project-local)", id);
                        return ScopedMemoryDto.From(localFound.Memory, localFound.Scope, localFound.ProjectRoot);
                    }
                }
                try
                {
                    var projectRef = new MemoryReference(memoryId, MemoryScopeKind.Project, _scoped!.ProjectRoot);
                    var found = await _scoped.GetByIdAsync(projectRef);
                    if (found is not null)
                    {
                        _logger?.LogInformation("Retrieved memory '{Id}' merged (found in project)", id);
                        return ScopedMemoryDto.From(found.Memory, found.Scope, found.ProjectRoot);
                    }
                }
                catch (ProjectScopeNotInitializedException)
                {
                    // Uninitialized project scope: fall through to global lookup.
                    _logger?.LogDebug("Project scope uninitialized; falling back to global memory read");
                }
                var global = await _scoped!.GetByIdAsync(MemoryReference.ForGlobal(memoryId));
                _logger?.LogInformation("Retrieved memory '{Id}' merged (found: {Found})", id, global is not null);
                return global is null ? null : ScopedMemoryDto.From(global.Memory, global.Scope, global.ProjectRoot);
            }
            if (HasScoped && _scoped is not null)
            {
                var normalizedGetScope = scope.ToLowerInvariant();
                var scopeKind = normalizedGetScope switch
                {
                    "global" => MemoryScopeKind.Global,
                    "project-local" => MemoryScopeKind.ProjectLocal,
                    _ => MemoryScopeKind.Project,
                };
                var reference = scopeKind switch
                {
                    MemoryScopeKind.Global => new MemoryReference(memoryId, scopeKind, null),
                    MemoryScopeKind.ProjectLocal => MemoryReference.ForProjectLocal(memoryId, _scoped.CanonicalRoot ?? _scoped.ProjectRoot ?? _scoped.Cwd),
                    _ => new MemoryReference(memoryId, scopeKind, _scoped.ProjectRoot),
                };
                var scopedResult = await _scoped.GetByIdAsync(reference);
                _logger?.LogInformation("Retrieved memory '{Id}' scope '{Scope}' (found: {Found})", id, scopeKind, scopedResult is not null);
                return scopedResult is null ? null : ScopedMemoryDto.From(scopedResult.Memory, scopedResult.Scope, scopedResult.ProjectRoot);
            }

            var result = await _memory.GetByIdAsync(memoryId);
            _logger?.LogInformation("Retrieved memory '{Id}' (found: {Found})", id, result is not null);
            return result is null ? null : ScopedMemoryDto.From(result, MemoryScopeKind.Project, null);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_get threw an exception (id={Id}, scope={Scope}, project={Project})", id, scope, project);
            throw;
        }
    }

    [McpServerTool(Name = "memory_list"), Description("List memories, optionally filtered by status.")]
    public async Task<IReadOnlyCollection<ScopedMemoryDto>> ListAsync(
        [Description("Filter by status: active, superseded, archived, or 'all'. Defaults to 'active'.")] string status = "active",
        [Description("Scope: project, project-local, global, or merged. Defaults to 'merged'.")] string scope = "merged")
    {
        try
        {
            if (HasScoped)
            {
                var normalizedStatus = status;
                MemoryStatus? filter = null;
                if (!string.IsNullOrWhiteSpace(normalizedStatus) && !normalizedStatus.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Enum.TryParse<MemoryStatus>(normalizedStatus, ignoreCase: true, out var parsed))
                    {
                        _logger?.LogWarning("memory_list failed: invalid status '{Status}'", status);
                        throw new ArgumentException($"Invalid memory status '{status}'. Valid statuses: {string.Join(", ", Enum.GetNames<MemoryStatus>())}, all", nameof(status));
                    }
                    filter = parsed;
                }

                var scoped = await _scoped!.ListAsync(scope, filter);
                var dtos = scoped.Select(s => ScopedMemoryDto.From(s.Memory, s.Scope, s.ProjectRoot)).ToList().AsReadOnly();
                _logger?.LogInformation("Listed {Count} memories scope '{Scope}' status '{Status}'", dtos.Count, scope, status);
                return dtos;
            }

            var all = await _memory.ListAllAsync();
            if (string.IsNullOrWhiteSpace(status) || status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                _logger?.LogInformation("Listed all {Count} memories", all.Count);
                return all.Select(m => ScopedMemoryDto.From(m, MemoryScopeKind.Project, null)).ToList().AsReadOnly();
            }

            if (!Enum.TryParse<MemoryStatus>(status, ignoreCase: true, out var memoryStatus))
            {
                _logger?.LogWarning("memory_list failed: invalid status '{Status}'", status);
                throw new ArgumentException($"Invalid memory status '{status}'. Valid statuses: {string.Join(", ", Enum.GetNames<MemoryStatus>())}, all", nameof(status));
            }

            var filtered = all.Where(m => m.Status == memoryStatus).ToList().AsReadOnly();
            _logger?.LogInformation("Listed {Count} memories filtered by status '{Status}'", filtered.Count, memoryStatus);
            return filtered.Select(m => ScopedMemoryDto.From(m, MemoryScopeKind.Project, null)).ToList().AsReadOnly();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_list threw an exception (scope={Scope}, status={Status})", scope, status);
            throw;
        }
    }

    [McpServerTool(Name = "memory_search"), Description("Search memories by keyword query.")]
    public async Task<IReadOnlyCollection<ScopedSearchResultDto>> SearchAsync(
        [Description("The search query")] string query,
        [Description("Maximum number of results to return. Defaults to 10.")] int limit = 10,
        [Description("Scope: project, project-local, global, or merged. Defaults to 'merged' (project-local + project + global).")] string scope = "merged")
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                _logger?.LogWarning("memory_search failed: query is empty");
                throw new ArgumentException("Query cannot be empty.", nameof(query));
            }

            if (HasScoped)
            {
                var scopedResults = await _scoped!.SearchAsync(query, scope, limit);
                var results = scopedResults.Select(ScopedSearchResultDto.From).ToList().AsReadOnly();
                _logger?.LogInformation("Search for '{Query}' scope '{Scope}' returned {Count} results", query, scope, results.Count);
                return results;
            }

            var fallback = await _memory.SearchAsync(query);
            if (limit > 0 && fallback.Count > limit)
            {
                fallback = fallback.Take(limit).ToList().AsReadOnly();
            }

            _logger?.LogInformation("Search for '{Query}' returned {Count} results", query, fallback.Count);
            return fallback.Select(r => new ScopedSearchResultDto(r.Id.Value, r.Rank, "project", null, null)).ToList().AsReadOnly();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_search threw an exception (query={Query}, scope={Scope}, limit={Limit})", query, scope, limit);
            throw;
        }
    }
}
