using System.ComponentModel;
using Eling.Backend.Dtos;
using Eling.Backend.Scope;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// MCP tools for the write-side of the memory store: create, delete.
/// </summary>
[McpServerToolType]
public sealed class MemoryWriteTool
{
    private readonly IMemoryService _memory;
    private readonly IScopedMemoryService? _scoped;
    private readonly IMemoryChangeNotifier _memoryChangeNotifier;
    private readonly ILogger<MemoryWriteTool>? _logger;
    private readonly IProjectScopePolicyStore? _projectScopePolicyStore;

    private bool HasScoped => _scoped is not null;

    public MemoryWriteTool(IMemoryService memory, ILogger<MemoryWriteTool>? logger = null, IMemoryChangeNotifier? notifier = null)
    {
        _memory = memory;
        _logger = logger;
        _memoryChangeNotifier = notifier ?? NullMemoryChangeNotifier.Instance;
    }

    public MemoryWriteTool(IScopedMemoryService scoped, ILogger<MemoryWriteTool>? logger = null, IMemoryChangeNotifier? notifier = null, IProjectScopePolicyStore? policyStore = null)
    {
        _scoped = scoped;
        _memory = scoped.ProjectService;
        _logger = logger;
        _memoryChangeNotifier = notifier ?? NullMemoryChangeNotifier.Instance;
        _projectScopePolicyStore = policyStore;
    }

    public MemoryWriteTool(IMemoryService memory, IScopedMemoryService scoped, ILogger<MemoryWriteTool>? logger = null, IMemoryChangeNotifier? notifier = null, IProjectScopePolicyStore? policyStore = null)
    {
        _memory = memory;
        _scoped = scoped;
        _logger = logger;
        _memoryChangeNotifier = notifier ?? NullMemoryChangeNotifier.Instance;
        _projectScopePolicyStore = policyStore;
    }

    [McpServerTool(Name = "memory_save"), Description("Save a memory to the knowledge store. Call this proactively whenever the turn contains something meant to outlive this conversation — either something the user states as durable (a standing rule or preference, a correction, a decision and its rationale, an explicit 'remember this') or a project/environment fact you observed while working that the tree does not already record. Do not wait for the words 'remember' or 'ingat', and never substitute a plain-text acknowledgement ('okay', 'noted', 'siap', 'sure') for the call: acknowledging without saving is a failure, and the acknowledgement and the save are additive. Skip transient task state, speculation, unverified claims, and anything already recorded in AGENTS.md, code, specs, or git history. The content is the main text to remember, and optional tags help with categorization. Provide 'project' with an explicit scope=\"project\" to target an existing ancestor scope; that combination works without an own .eling in this workspace and never creates one (do not call memory_init_project just to write to a parent), and pairing 'project' with the default 'project-local' or with 'global' throws. The content MUST carry the intent — the durable rule, decision, fact, and its reason — never a fragment of the user's message: no quotes or lightly reworded copies of their words, no narration of the exchange, no diary-style retell. Stranger test before saving: could a future session apply this memory without knowing this conversation? If not, rewrite it as the convention itself; if the only substance is the quote, do not save at all. When the response carries `reviewCandidates`, no semantic judge compared them with this memory: do it yourself right away and follow `reviewHint`.")]
    public async Task<SaveMemoryResponse> SaveAsync(
        [Description("The content to remember — the durable rule, decision, fact and why, standalone; never a fragment of the user's message (no quotes, no exchange narration)")] string content,
        [Description("Type of memory: fact, preference, decision, lesson, note. Defaults to 'fact'.")] string type = "fact",
        [Description("Optional tags for categorization")] string[]? tags = null,
        [Description("Optional source reference")] string? source = null,
        [Description("Scope: project | project-local | global. Defaults to 'project-local' (machine-only, never committed) — pass scope explicitly on every save; the default is local on purpose. Use 'global' only for knowledge that holds in a DIFFERENT, unrelated project (general coding knowledge, cross-project preferences, tooling and workflow rules, behavior lessons). Use 'project' (committed .eling/memories/, shared via git) ONLY when the user explicitly wants this specific memory shared for this repo — 'probably shareable someday' is not a signal; content must be durable and secret-free.")] string scope = MemoryScopeLabels.DefaultSaveScope,
        [Description("Optional logical name of an ancestor project to target (e.g. the parent .eling). Must be paired with explicit scope=\"project\" — combining it with the default 'project-local' or with 'global' throws ArgumentException. Works without an own .eling in this workspace; never creates a scope. Do not call memory_init_project just to write to a parent.")] string? project = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                _logger?.LogWarning("memory_save failed: content is empty");
                throw new ArgumentException("Content cannot be empty.", nameof(content));
            }

            if (string.IsNullOrWhiteSpace(type))
            {
                type = "fact";
            }

            if (!Enum.TryParse<MemoryType>(type, ignoreCase: true, out var memoryType))
            {
                _logger?.LogWarning("memory_save failed: invalid type '{Type}'", type);
                throw new ArgumentException($"Invalid memory type '{type}'. Valid types: {string.Join(", ", Enum.GetNames<MemoryType>())}", nameof(type));
            }

            var memory = new Memory(memoryType, content, tags, source);
            if (HasScoped && _scoped is not null)
            {
                if (!string.IsNullOrWhiteSpace(project))
                {
                    if (scope.Trim().Equals("global", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("Cannot target a project scope while scope is 'global'.", nameof(project));
                    }
                    if (scope.Trim().Equals("project-local", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException("Cannot target an ancestor project scope while scope is 'project-local'.", nameof(project));
                    }
                    var targetRoot = _scoped.ResolveAncestorProjectRoot(project);
                    var targetSaved = await _scoped.SaveToProjectAsync(memory, targetRoot);
                    _logger?.LogInformation("Saved memory '{Id}' with action '{Action}' to ancestor project '{Project}'", targetSaved.Id, targetSaved.Action, project);
                    await _memoryChangeNotifier.NotifyAsync("coordinator");
                    await _scoped.RebuildProjectIndexAsync(targetRoot);
                    return SaveMemoryResponse.From(targetSaved);
                }

                var wantsGlobal = string.Equals(scope?.Trim(), "global", StringComparison.OrdinalIgnoreCase);
                var projectScopeDisabled = false;
                if (!wantsGlobal && _projectScopePolicyStore is not null)
                {
                    var policy = await _projectScopePolicyStore.LoadAsync();
                    projectScopeDisabled = policy.Resolve(_scoped.Cwd) == ProjectScopeDecision.Disabled;
                }

                if (projectScopeDisabled && !wantsGlobal)
                {
                    // Declined init: project-bound saves land in the machine-only
                    // project-local shard — never global, never a shared scope.
                    var localSaved = await _scoped.SaveAsync(memory, "project-local");
                    _logger?.LogInformation("Saved memory '{Id}' with action '{Action}' to project-local (project scope disabled)", localSaved.Id, localSaved.Action);
                    await _memoryChangeNotifier.NotifyAsync("coordinator");
                    await _scoped.RebuildIndexAsync("project-local");
                    return SaveMemoryResponse.From(
                        localSaved,
                        projectScopeDisabled: true,
                        note: "Project scope is disabled for this workspace; saved to project-local (machine-only, never committed).");
                }

                try
                {
                    var scoped = await _scoped.SaveAsync(memory, scope);
                    _logger?.LogInformation("Saved memory '{Id}' with action '{Action}' scope '{Scope}' type '{Type}' ({Reason})", scoped.Id, scoped.Action, scoped.Memory.Type, scoped.Scope, scoped.Reason);
                    await _memoryChangeNotifier.NotifyAsync("coordinator");

                    if (scoped.Scope == MemoryScopeKind.Global)
                    {
                        await _scoped.RebuildIndexAsync("global");
                    }
                    else if (scoped.Scope == MemoryScopeKind.ProjectLocal)
                    {
                        await _scoped.RebuildIndexAsync("project-local");
                    }
                    else if (!string.IsNullOrWhiteSpace(scoped.ProjectRoot) && !string.Equals(scoped.ProjectRoot.TrimEnd(Path.DirectorySeparatorChar), _scoped.Cwd.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    {
                        await _scoped.RebuildProjectIndexAsync(scoped.ProjectRoot);
                    }
                    else
                    {
                        await _scoped.RebuildIndexAsync("project");
                    }

                    return SaveMemoryResponse.From(scoped);
                }
                catch (ProjectScopeNotInitializedException ex)
                {
                    // Empty chain (no .eling anywhere up): save straight to the
                    // machine-only shard instead of blocking. Sharing via git
                    // still needs init — the note tells the agent to offer
                    // memory_init_project when the user wants that. Explicit
                    // ancestor targeting keeps blocking, as does an unwired
                    // local tier (InvalidOperationException below).
                    if (string.IsNullOrWhiteSpace(project) && _scoped is not null && _scoped.ChainRoots.Count == 0)
                    {
                        try
                        {
                            var localSaved = await _scoped.SaveAsync(memory, "project-local");
                            _logger?.LogInformation("Saved memory '{Id}' to project-local (no project scope initialized)", localSaved.Id);
                            await _memoryChangeNotifier.NotifyAsync("coordinator");
                            await _scoped.RebuildIndexAsync("project-local");
                            return SaveMemoryResponse.From(
                                localSaved,
                                note: "No project scope initialized; saved to project-local (machine-only, never committed). Offer memory_init_project if the user wants this shared via git.");
                        }
                        catch (Exception localEx) when (localEx is ProjectScopeNotInitializedException or InvalidOperationException)
                        {
                            // No local tier to fall back to — fall through to init-required.
                            _logger?.LogDebug(localEx, "No local tier to fall back to; falling through to init-required");
                        }
                    }
                    _logger?.LogWarning("memory_save blocked: {Message}", ex.Message);
                    return SaveMemoryResponse.FromInitRequired(ex.Cwd, ex.ParentNames);
                }
            }

            var saved = await _memory.SaveAsync(memory);
            _logger?.LogInformation("Saved memory '{Id}' with action '{Action}' type '{Type}' and {TagCount} tags ({Reason})", saved.Id, saved.Action, saved.Type, saved.Tags.Count, saved.Reason);
            await _memoryChangeNotifier.NotifyAsync("coordinator");
            await _memory.RebuildIndexAsync();
            return SaveMemoryResponse.From(saved, scope);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_save threw an exception (scope={Scope}, type={Type})", scope, type);
            throw;
        }
    }

    [McpServerTool(Name = "memory_delete"), Description("Delete one or more memories by ID. Provide 'id' for a single memory or 'ids' for a batch (max 50), not both. An id is looked up in the requested scope first, then across project-local, project and global, so you do not need to know which tier holds it; when the same id exists in several tiers only the nearest match is deleted. Returns a bool for a single id and per-id results (with the scope actually deleted from) for a batch. Provide 'project' to target an existing ancestor scope; this works without an own .eling in this workspace and never creates a scope.")]
    public async Task<MemoryDeleteResult> DeleteAsync(
        [Description("The ULID of the memory to delete. Use 'ids' for a batch.")] string? id = null,
        [Description("Scope: project, project-local, or global. Tried first for each id; the other scopes are tried after it when the id is not found there. Defaults to 'project'.")] string scope = "project",
        [Description("Optional logical name of an ancestor project to target (e.g. the parent .eling). Works without an own .eling in this workspace; never creates a scope. Do not call memory_init_project just to write to a parent.")] string? project = null,
        [Description("Batch: the ULIDs to delete (max 50). Provide this OR 'id', not both. Malformed or missing ids are reported per id in the result.")] IReadOnlyList<string>? ids = null)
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
                return new MemoryDeleteResult(false, await DeleteByIdsAsync(ids!, scope, project));
            }

            return new MemoryDeleteResult(await DeleteSingleAsync(id!, scope, project), null);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "memory_delete threw an exception (id={Id}, scope={Scope}, ids={IdCount})", id, scope, ids?.Count);
            throw;
        }
    }

    private const int MaxBatchIds = 50;

    private async Task<bool> DeleteSingleAsync(string id, string scope, string? project)
    {
        var memoryId = MemoryId.Parse(id);
        string? targetRoot = null;
        if (HasScoped && _scoped is not null && !string.IsNullOrWhiteSpace(project))
        {
            targetRoot = _scoped.ResolveAncestorProjectRoot(project);
        }

        string? deletedTier = null;
        bool deleted;
        if (targetRoot is not null)
        {
            deleted = await DeleteCoreAsync(memoryId, scope, targetRoot);
            deletedTier = deleted ? "project" : null;
        }
        else if (HasScoped)
        {
            var item = await DeleteByTiersAsync(memoryId, id, scope);
            deleted = item.Deleted;
            deletedTier = item.Scope;
        }
        else
        {
            deleted = await DeleteCoreAsync(memoryId, scope, null);
            deletedTier = deleted ? NormalizeScope(scope) : null;
        }

        _logger?.LogInformation("Deleted memory '{Id}' scope '{Scope}' project '{Project}' (result: {Result})", id, scope, project, deleted);
        if (deleted)
        {
            await _memoryChangeNotifier.NotifyAsync("coordinator");
            if (HasScoped && _scoped is not null)
            {
                if (targetRoot is not null)
                {
                    await _scoped.RebuildProjectIndexAsync(targetRoot);
                }
                else
                {
                    await _scoped.RebuildIndexAsync(deletedTier);
                }
            }
            else
            {
                await _memory.RebuildIndexAsync();
            }
        }
        return deleted;
    }

    private async Task<MemoryBatchDeleteResponse> DeleteByIdsAsync(IReadOnlyList<string> ids, string scope, string? project)
    {
        string? targetRoot = null;
        if (HasScoped && _scoped is not null && !string.IsNullOrWhiteSpace(project))
        {
            targetRoot = _scoped.ResolveAncestorProjectRoot(project);
        }

        var cache = new Dictionary<string, MemoryDeleteItem>(StringComparer.Ordinal);
        var results = new List<MemoryDeleteItem>(ids.Count);
        var tiersTouched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in ids)
        {
            var key = raw ?? string.Empty;
            if (!cache.TryGetValue(key, out var item))
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    item = new MemoryDeleteItem(key, false, null, "Id cannot be empty.");
                }
                else
                {
                    try
                    {
                        var memoryId = MemoryId.Parse(key);
                        if (targetRoot is not null)
                        {
                            var deleted = await DeleteCoreAsync(memoryId, scope, targetRoot);
                            if (deleted)
                            {
                                tiersTouched.Add("project");
                            }
                            item = new MemoryDeleteItem(key, deleted, deleted ? project : null, null);
                        }
                        else if (!HasScoped)
                        {
                            var deleted = await DeleteCoreAsync(memoryId, scope, null);
                            item = new MemoryDeleteItem(key, deleted, deleted ? NormalizeScope(scope) : null, null);
                        }
                        else
                        {
                            item = await DeleteByTiersAsync(memoryId, key, scope);
                            if (item.Deleted && item.Scope is not null)
                            {
                                tiersTouched.Add(item.Scope);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or FormatException)
                    {
                        item = new MemoryDeleteItem(key, false, null, ex.Message);
                    }
                }

                cache[key] = item;
            }

            results.Add(item);
        }

        var indexRebuilt = false;
        if (results.Any(r => r.Deleted))
        {
            await _memoryChangeNotifier.NotifyAsync("coordinator");
            if (HasScoped && _scoped is not null)
            {
                if (targetRoot is not null)
                {
                    await _scoped.RebuildProjectIndexAsync(targetRoot);
                }
                else
                {
                    await _scoped.RebuildIndexAsync(tiersTouched.Count == 1 ? tiersTouched.First() : "merged");
                }
            }
            else
            {
                await _memory.RebuildIndexAsync();
            }
            indexRebuilt = true;
        }

        return new MemoryBatchDeleteResponse(
            results,
            results.Where(r => r.Deleted).Select(r => r.Id).ToList(),
            results.Where(r => !r.Deleted && r.Error is null).Select(r => r.Id).ToList(),
            indexRebuilt);
    }

    private async Task<MemoryDeleteItem> DeleteByTiersAsync(MemoryId memoryId, string rawId, string requestedScope)
    {
        var requested = NormalizeScope(requestedScope);
        var order = new List<string> { requested };
        foreach (var tier in new[] { "project-local", "project", "global" })
        {
            if (!order.Contains(tier, StringComparer.OrdinalIgnoreCase))
            {
                order.Add(tier);
            }
        }

        foreach (var tier in order)
        {
            if (await DeleteCoreAsync(memoryId, tier, null))
            {
                return new MemoryDeleteItem(rawId, true, tier, null);
            }
        }

        return new MemoryDeleteItem(rawId, false, null, null);
    }

    private async Task<bool> DeleteCoreAsync(MemoryId memoryId, string scope, string? ancestorRoot)
    {
        if (HasScoped && _scoped is not null)
        {
            if (ancestorRoot is not null)
            {
                return await _scoped.DeleteAsync(MemoryReference.ForProject(memoryId, ancestorRoot));
            }

            var scopeKind = NormalizeScope(scope) switch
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
            return await _scoped.DeleteAsync(reference);
        }

        return await _memory.DeleteAsync(memoryId);
    }

    private static string NormalizeScope(string? scope)
    {
        return (scope ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "global" => "global",
            "project-local" => "project-local",
            _ => "project",
        };
    }
}

