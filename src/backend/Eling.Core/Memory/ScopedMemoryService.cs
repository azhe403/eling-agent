using Eling.Core.Audit;
using Eling.Core.Exceptions;
using Eling.Core.Memory.Storage;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Memory;

public sealed class ScopedMemoryService : IScopedMemoryService
{
    private readonly IReadOnlyList<ProjectLevel> _levels;
    private readonly IMemoryService _globalMemoryService;
    private readonly IMemoryService? _localMemoryService;
    private readonly string? _canonicalRoot;
    private readonly IMemoryScopePolicy _memoryScopePolicy;
    private readonly IMemoryMerger _memoryMerger;
    private readonly string _cwd;
    private readonly SmartSaveOptions _smartSave;
    private readonly MemoryAuditRecorder _memoryAuditRecorder;
    private readonly ILogger<ScopedMemoryService>? _logger;

    public IReadOnlyList<string> ChainRoots => _levels.Select(l => l.Scope.Root).ToList().AsReadOnly();

    public bool IsInitialized => _levels.Count > 0;

    public bool HasOwnScope =>
        _levels.Count > 0 &&
        string.Equals(
            _levels[0].Scope.Root.TrimEnd(Path.DirectorySeparatorChar),
            _cwd.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    public string Cwd => _cwd;

    public IMemoryService GlobalService => _globalMemoryService;

    public IMemoryService? LocalService => _localMemoryService;

    public string? CanonicalRoot => _canonicalRoot;

    public string? ProjectRoot => _levels.Count > 0 ? _levels[0].Scope.Root : null;

    public IMemoryService ProjectService =>
        _levels.Count > 0
            ? _levels[0].Service
            : throw new ProjectScopeNotInitializedException(_cwd);

    /// <summary>
    /// Resolves the logical name (last path segment) of an ancestor scope to its
    /// root. Works without an own <c>.eling</c> in this workspace, never creates a
    /// scope, and throws <see cref="InvalidProjectTargetException"/> when the name is
    /// unknown or the chain has no levels at all.
    /// </summary>
    public string ResolveAncestorProjectRoot(string projectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);

        var ancestorLevels = _levels.Skip(HasOwnScope ? 1 : 0).ToList();
        var available = ancestorLevels.Select(l => ProjectNameOf(l.Scope.Root)).ToList().AsReadOnly();

        if (!HasOwnScope && _levels.Count == 0)
        {
            throw new InvalidProjectTargetException(
                projectName,
                "this workspace has no project scope anywhere; initialize one before targeting a project",
                available);
        }

        var trimmed = projectName.Trim();
        var match = ancestorLevels.FirstOrDefault(l =>
            string.Equals(ProjectNameOf(l.Scope.Root), trimmed, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            throw new InvalidProjectTargetException(
                projectName,
                "not a known ancestor scope of this workspace",
                available);
        }

        return match.Scope.Root;
    }

    /// <summary>
    /// Saves into a specific existing project level of the chain (used for
    /// explicit ancestor writes). The level must already be part of the chain, so
    /// no scope is ever created here.
    /// </summary>
    public async Task<ScopedMemorySaveResult> SaveToProjectAsync(Memory memory, string targetProjectRoot)
    {
        var result = await SaveToProjectCoreAsync(memory, targetProjectRoot);
        await _memoryAuditRecorder.RecordSaveAsync(result);
        return result;
    }

    private async Task<ScopedMemorySaveResult> SaveToProjectCoreAsync(Memory memory, string targetProjectRoot)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProjectRoot);

        if (_levels.Count == 0)
        {
            throw new ProjectScopeNotInitializedException(_cwd);
        }

        var level = ResolveLevelByRoot(targetProjectRoot)
            ?? throw new InvalidProjectTargetException(
                ProjectNameOf(targetProjectRoot),
                "not a known project scope level of this workspace",
                _levels.Select(l => ProjectNameOf(l.Scope.Root)).ToList().AsReadOnly());

        var targetResult = await level.Service.SaveAsync(memory);
        targetResult = targetResult with { ReviewCandidates = MergeableCandidates(targetResult, level) };
        var targetScoped = new ScopedMemory(targetResult.Memory, MemoryScopeKind.Project, level.Scope.Root);
        ScopedMemory? targetPrevious = targetResult.Previous is null
            ? null
            : new ScopedMemory(targetResult.Previous, MemoryScopeKind.Project, level.Scope.Root);

        var duplicateHints = new List<string>();
        for (int i = 0; i < _levels.Count; i++)
        {
            var otherLevel = _levels[i];
            if (string.Equals(otherLevel.Scope.Root, level.Scope.Root, StringComparison.OrdinalIgnoreCase))
                continue;

            var otherMatch = await otherLevel.Service.FindActiveSimilarAsync(memory, _smartSave.CrossScopeDuplicateThreshold);
            if (otherMatch is not null)
                duplicateHints.Add($"project '{ProjectNameOf(otherLevel.Scope.Root)}' (memory '{otherMatch.Id}')");
        }

        var globalDup = await _globalMemoryService.FindActiveSimilarAsync(memory, _smartSave.CrossScopeDuplicateThreshold);
        if (globalDup is not null)
            duplicateHints.Add($"global scope (memory '{globalDup.Id}')");

        var combinedReason = targetResult.Reason;
        if (duplicateHints.Count > 0)
            combinedReason = $"{combinedReason}; similar active memory also exists in {string.Join(", ", duplicateHints)} — consider promote/move to consolidate";

        return new ScopedMemorySaveResult(targetScoped, targetResult.Action, targetPrevious, targetResult.NearMatches, combinedReason, targetResult.MatchScore, targetResult.ReviewCandidates);
    }

    /// <summary>Rebuilds the search index of a single project level of the chain.</summary>
    public async Task RebuildProjectIndexAsync(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        var level = ResolveLevelByRoot(projectRoot);
        if (level is not null)
        {
            await level.Service.RebuildIndexAsync();
        }
    }

    private ProjectLevel? ResolveLevelByRoot(string projectRoot)
    {
        var target = projectRoot.TrimEnd(Path.DirectorySeparatorChar);
        return _levels.FirstOrDefault(l =>
            string.Equals(
                l.Scope.Root.TrimEnd(Path.DirectorySeparatorChar),
                target,
                StringComparison.OrdinalIgnoreCase));
    }

    private static string ProjectNameOf(string root) =>
        Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar));

    /// <summary>Old single-project ctor, kept as an N=1 chain wrapper.</summary>
    public ScopedMemoryService(
        IMemoryService projectService,
        IMemoryService globalService,
        IMemoryScopePolicy policy,
        IMemoryMerger merger,
        string? projectRoot,
        IMemoryService? localService = null,
        string? canonicalRoot = null,
        IAuditLogger? auditLogger = null,
        ILogger<ScopedMemoryService>? logger = null)
        : this(
            [new ProjectLevel(new ProjectScope(projectRoot ?? Directory.GetCurrentDirectory()), projectService)],
            globalService,
            policy,
            merger,
            projectRoot ?? Directory.GetCurrentDirectory(),
            localService: localService,
            canonicalRoot: canonicalRoot,
            auditLogger: auditLogger,
            logger: logger)
    {
    }

    public ScopedMemoryService(
        IReadOnlyList<ProjectLevel> levels,
        IMemoryService globalService,
        IMemoryScopePolicy policy,
        IMemoryMerger merger,
        string cwd,
        SmartSaveOptions? smartSave = null,
        IMemoryService? localService = null,
        string? canonicalRoot = null,
        IAuditLogger? auditLogger = null,
        ILogger<ScopedMemoryService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(levels);
        ArgumentNullException.ThrowIfNull(globalService);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(merger);
        ArgumentException.ThrowIfNullOrWhiteSpace(cwd);
        _levels = levels;
        _globalMemoryService = globalService;
        _memoryScopePolicy = policy;
        _memoryMerger = merger;
        _cwd = Path.GetFullPath(cwd);
        _smartSave = smartSave ?? new SmartSaveOptions();
        _localMemoryService = localService;
        _canonicalRoot = string.IsNullOrWhiteSpace(canonicalRoot) ? null : Path.GetFullPath(canonicalRoot);
        // Optional so every existing construction site keeps compiling: without a
        // logger the service records nothing (NullAuditLogger), which is the
        // same behaviour it had before the audit trail existed.
        _memoryAuditRecorder = MemoryAuditRecorder.Create(auditLogger);
        _logger = logger;
    }

    private IMemoryService LocalOrThrow() =>
        _localMemoryService ?? throw new InvalidOperationException(
            "Project-local memory is not wired for this workspace. Wire an IMemoryService for the canonical shard.");

    private IMemoryService ResolveService(MemoryScopeKind kind) =>
        kind == MemoryScopeKind.Project ? HeadOrThrow() : _globalMemoryService;

    private IMemoryService HeadOrThrow() =>
        _levels.Count > 0
            ? _levels[0].Service
            : throw new ProjectScopeNotInitializedException(_cwd);

    private IMemoryService ResolveProjectLevel(string? projectRoot)
    {
        if (_levels.Count == 0)
        {
            throw new ProjectScopeNotInitializedException(_cwd);
        }
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return _levels[0].Service;
        }
        var target = Path.GetFullPath(projectRoot);
        return _levels.FirstOrDefault(l =>
            string.Equals(
                l.Scope.Root.TrimEnd(Path.DirectorySeparatorChar),
                target.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))?.Service ?? _levels[0].Service;
    }

    /// <summary>
    /// The service a reference-based mutation targets, with the scope and project
    /// root the operation's audit entry carries. A null service means the
    /// project-local tier is not wired for this workspace.
    /// </summary>
    private IMemoryService? ResolveMutationService(
        MemoryReference reference,
        out MemoryScopeKind kind,
        out string? projectRoot)
    {
        kind = reference.Scope;
        if (reference.Scope == MemoryScopeKind.ProjectLocal)
        {
            projectRoot = reference.ProjectRoot ?? _canonicalRoot;
            return _localMemoryService;
        }

        if (reference.Scope == MemoryScopeKind.Project)
        {
            // Same fallback the read paths use: an unmatched or absent root reads
            // and writes the head level, so the entry names the head level too.
            projectRoot = reference.ProjectRoot ?? (_levels.Count > 0 ? _levels[0].Scope.Root : null);
            return ResolveProjectLevel(reference.ProjectRoot);
        }

        projectRoot = null;
        return _globalMemoryService;
    }

    public async Task<ScopedMemorySaveResult> SaveAsync(Memory memory, string? scope = null)
    {
        var result = await SaveCoreAsync(memory, scope);
        // One entry per save, whatever path it took: a create, a smart-save
        // merge, or a cross-scope match that updated another tier (design §8).
        await _memoryAuditRecorder.RecordSaveAsync(result);
        return result;
    }

    private async Task<ScopedMemorySaveResult> SaveCoreAsync(Memory memory, string? scope = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        var kind = _memoryScopePolicy.Resolve(scope);
        if (kind == MemoryScopeKind.ProjectLocal)
        {
            return await SaveToLocalAsync(memory);
        }
        if (kind == MemoryScopeKind.Project && !HasOwnScope)
        {
            // Without an own scope every chain level is an ancestor, so each one is a named parent.
            throw new ProjectScopeNotInitializedException(_cwd, _levels.Select(l => ProjectNameOf(l.Scope.Root)).ToList());
        }

        var primaryService = kind == MemoryScopeKind.Project ? _levels[0].Service : _globalMemoryService;
        var primaryRoot = kind == MemoryScopeKind.Project ? _levels[0].Scope.Root : null;

        var matchInPrimary = await primaryService.FindActiveSimilarAsync(memory, _smartSave.DuplicateThreshold);
        if (matchInPrimary is not null)
        {
            var saveResult = await primaryService.SaveAsync(memory);
            var scoped = new ScopedMemory(saveResult.Memory, kind, primaryRoot);
            ScopedMemory? previous = saveResult.Previous is null ? null : new ScopedMemory(saveResult.Previous, kind, primaryRoot);
            return new ScopedMemorySaveResult(scoped, saveResult.Action, previous, saveResult.NearMatches, saveResult.Reason, saveResult.MatchScore, saveResult.ReviewCandidates);
        }

        if (kind == MemoryScopeKind.Project)
        {
            for (int i = 1; i < _levels.Count; i++)
            {
                var ancestor = _levels[i];
                var ancestorMatch = await ancestor.Service.FindActiveSimilarAsync(memory, _smartSave.CrossScopeDuplicateThreshold);
                if (ancestorMatch is not null)
                {
                    var saveResult = await ancestor.Service.SaveAsync(memory);
                    var scoped = new ScopedMemory(saveResult.Memory, MemoryScopeKind.Project, ancestor.Scope.Root);
                    ScopedMemory? previous = saveResult.Previous is null ? null : new ScopedMemory(saveResult.Previous, MemoryScopeKind.Project, ancestor.Scope.Root);
                    var reason = $"cross-scope-match: updated existing active memory '{ancestorMatch.Id}' in ancestor project '{ProjectNameOf(ancestor.Scope.Root)}'";
                    return new ScopedMemorySaveResult(scoped, saveResult.Action, previous, saveResult.NearMatches, reason, saveResult.MatchScore, MergeableCandidates(saveResult, ancestor));
                }
            }

            var globalMatch = await _globalMemoryService.FindActiveSimilarAsync(memory, _smartSave.CrossScopeDuplicateThreshold);
            if (globalMatch is not null)
            {
                var saveResult = await _globalMemoryService.SaveAsync(memory);
                var scoped = new ScopedMemory(saveResult.Memory, MemoryScopeKind.Global, null);
                ScopedMemory? previous = saveResult.Previous is null ? null : new ScopedMemory(saveResult.Previous, MemoryScopeKind.Global, null);
                var reason = $"cross-scope-match: updated existing active memory '{globalMatch.Id}' in global scope";
                return new ScopedMemorySaveResult(scoped, saveResult.Action, previous, saveResult.NearMatches, reason, saveResult.MatchScore, saveResult.ReviewCandidates);
            }
        }
        else if (kind == MemoryScopeKind.Global)
        {
            for (int i = 0; i < _levels.Count; i++)
            {
                var level = _levels[i];
                var projectMatch = await level.Service.FindActiveSimilarAsync(memory, _smartSave.CrossScopeDuplicateThreshold);
                if (projectMatch is not null)
                {
                    var saveResult = await level.Service.SaveAsync(memory);
                    saveResult = saveResult with { ReviewCandidates = MergeableCandidates(saveResult, level) };
                    var scoped = new ScopedMemory(saveResult.Memory, MemoryScopeKind.Project, level.Scope.Root);
                    ScopedMemory? previous = saveResult.Previous is null ? null : new ScopedMemory(saveResult.Previous, MemoryScopeKind.Project, level.Scope.Root);
                    var reason = $"cross-scope-match: updated existing active memory '{projectMatch.Id}' in project scope '{ProjectNameOf(level.Scope.Root)}'";
                    return new ScopedMemorySaveResult(scoped, saveResult.Action, previous, saveResult.NearMatches, reason, saveResult.MatchScore, saveResult.ReviewCandidates);
                }
            }
        }

        var createdResult = await primaryService.SaveAsync(memory);
        var createdScoped = new ScopedMemory(createdResult.Memory, kind, primaryRoot);
        ScopedMemory? createdPrevious = createdResult.Previous is null ? null : new ScopedMemory(createdResult.Previous, kind, primaryRoot);
        return new ScopedMemorySaveResult(createdScoped, createdResult.Action, createdPrevious, createdResult.NearMatches, createdResult.Reason, createdResult.MatchScore, createdResult.ReviewCandidates);
    }

    /// <summary>
    /// The candidates the caller can act on: memory maintenance only reaches the head
    /// project level, so a merge inside an ancestor project would silently do nothing.
    /// </summary>
    private IReadOnlyCollection<Memory> MergeableCandidates(MemorySaveResult result, ProjectLevel level)
        => ReferenceEquals(level, _levels[0]) ? result.ReviewCandidates : [];

    /// <summary>
    /// Explicit scope always wins: project-local saves go straight to the
    /// canonical shard with no cross-tier reroute.
    /// </summary>
    private async Task<ScopedMemorySaveResult> SaveToLocalAsync(Memory memory)
    {
        var local = LocalOrThrow();
        var saveResult = await local.SaveAsync(memory);
        var scoped = new ScopedMemory(saveResult.Memory, MemoryScopeKind.ProjectLocal, _canonicalRoot);
        ScopedMemory? previous = saveResult.Previous is null
            ? null
            : new ScopedMemory(saveResult.Previous, MemoryScopeKind.ProjectLocal, _canonicalRoot);
        return new ScopedMemorySaveResult(scoped, saveResult.Action, previous, saveResult.NearMatches, saveResult.Reason, saveResult.MatchScore, saveResult.ReviewCandidates);
    }

    public async Task<ScopedMemory?> GetByIdAsync(MemoryReference reference)
    {
        var found = await GetByIdCoreAsync(reference);
        // memory_get: the scope and root actually read (the reference's own when
        // the memory is not there to say).
        await _memoryAuditRecorder.RecordGetAsync(
            found?.Scope ?? reference.Scope,
            found?.ProjectRoot ?? reference.ProjectRoot,
            reference.Id,
            found is not null);
        return found;
    }

    public Task<ScopedMemory?> GetSearchHitAsync(ScopedSearchResult hit)
    {
        ArgumentNullException.ThrowIfNull(hit);
        return GetByIdCoreAsync(new MemoryReference(hit.Id, hit.Scope, hit.ProjectRoot));
    }

    private async Task<ScopedMemory?> GetByIdCoreAsync(MemoryReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.Scope == MemoryScopeKind.ProjectLocal)
        {
            if (_localMemoryService is null) return null;
            var local = await _localMemoryService.GetByIdAsync(reference.Id);
            return local is null ? null : new ScopedMemory(local, MemoryScopeKind.ProjectLocal, reference.ProjectRoot ?? _canonicalRoot);
        }
        if (reference.Scope == MemoryScopeKind.Project)
        {
            var service = ResolveProjectLevel(reference.ProjectRoot);
            var memory = await service.GetByIdAsync(reference.Id);
            return memory is null ? null : new ScopedMemory(memory, MemoryScopeKind.Project, reference.ProjectRoot ?? _levels[0].Scope.Root);
        }
        var global = await _globalMemoryService.GetByIdAsync(reference.Id);
        return global is null ? null : new ScopedMemory(global, MemoryScopeKind.Global, null);
    }

    public async Task<ScopedMemory?> GetByIdAsync(MemoryId id, string? scope)
    {
        var kind = _memoryScopePolicy.Resolve(scope);
        var found = await GetByIdCoreAsync(id, scope);
        if (found is not null)
        {
            await _memoryAuditRecorder.RecordGetAsync(found.Scope, found.ProjectRoot, id, found: true);
            return found;
        }

        // Not found: the scope that was asked for is still what the read was
        // against, so the attempt is recorded rather than dropped.
        await _memoryAuditRecorder.RecordGetAsync(kind, projectRoot: null, id, found: false);
        return null;
    }

    private async Task<ScopedMemory?> GetByIdCoreAsync(MemoryId id, string? scope)
    {
        var kind = _memoryScopePolicy.Resolve(scope);
        if (kind == MemoryScopeKind.ProjectLocal)
        {
            if (_localMemoryService is null) return null;
            var local = await _localMemoryService.GetByIdAsync(id);
            return local is null ? null : new ScopedMemory(local, kind, _canonicalRoot);
        }
        if (kind == MemoryScopeKind.Project && _levels.Count == 0)
        {
            return null;
        }
        var service = kind == MemoryScopeKind.Project ? _levels[0].Service : _globalMemoryService;
        var memory = await service.GetByIdAsync(id);
        return memory is null ? null : new ScopedMemory(memory, kind, kind == MemoryScopeKind.Project ? _levels[0].Scope.Root : null);
    }

    public async Task<bool> DeleteAsync(MemoryReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var service = ResolveMutationService(reference, out var kind, out var projectRoot);
        if (service is null)
        {
            return false;
        }

        // The removed state is the entry's before-side (design §4.2), so it is
        // read before the delete takes it. Best effort: a snapshot read that
        // fails leaves the entry without its before-state, never breaks the
        // delete.
        Memory? removed = null;
        try
        {
            removed = await service.GetByIdAsync(reference.Id);
        }
        catch (Exception ex)
        {
            // The delete below reads and writes the same storage; a failure here
            // is the storage's to report, not the audit snapshot's.
            _logger?.LogWarning(ex, "Audit snapshot read before delete failed for memory {MemoryId}; before-state not captured", reference.Id);
        }

        var deleted = await service.DeleteAsync(reference.Id);
        if (deleted && removed is not null)
        {
            await _memoryAuditRecorder.RecordDeleteAsync(new ScopedMemory(removed, kind, projectRoot));
        }

        return deleted;
    }

    public async Task<IReadOnlyCollection<ScopedMemory>> ListAsync(string? scope = null, MemoryStatus? status = null)
    {
        var result = await ListCoreAsync(scope, status);
        // memory_list: an access entry with the count, never the contents.
        await _memoryAuditRecorder.RecordListAsync(result.Count);
        return result;
    }

    public async Task<ScopedMemoryListing> ListWithActiveAsync(string? scope = null)
    {
        var normalized = string.IsNullOrWhiteSpace(scope) ? "merged" : scope.Trim().ToLowerInvariant();
        if (normalized is not ("merged" or "all"))
        {
            // Single-source scopes: the active set is a plain filter of the listing.
            var all = await ListAsync(scope, null);
            var active = all.Where(s => s.Memory.Status == MemoryStatus.Active).ToList().AsReadOnly();
            return new ScopedMemoryListing { All = all, Active = active };
        }

        // Merged scope: MergeLists keeps the first level that holds an id, so
        // filtering by status before the merge (ListAsync(scope, Active)) can
        // pick a different copy than filtering after it. Read each store once
        // and build both views from those reads, so they match the old calls.
        var localAll = _localMemoryService is null ? new List<Memory>() : (await _localMemoryService.ListAllAsync()).ToList();
        var levelsAll = new List<List<Memory>>(_levels.Count);
        foreach (var level in _levels)
        {
            levelsAll.Add((await level.Service.ListAllAsync()).ToList());
        }
        var globalAll = (await _globalMemoryService.ListAllAsync()).ToList();

        var allMerged = _memoryMerger.MergeLists(
            _levels.Select((level, i) => new MemoryLevel(level.Scope.Root, levelsAll[i])).ToList(),
            localAll,
            _canonicalRoot,
            globalAll);
        var activeMerged = _memoryMerger.MergeLists(
            _levels.Select((level, i) => new MemoryLevel(level.Scope.Root, levelsAll[i].Where(IsActive).ToList())).ToList(),
            localAll.Where(IsActive).ToList(),
            _canonicalRoot,
            globalAll.Where(IsActive).ToList());

        var allScoped = allMerged.ToList();
        await _memoryAuditRecorder.RecordListAsync(allScoped.Count);
        return new ScopedMemoryListing
        {
            All = allScoped.AsReadOnly(),
            Active = activeMerged.ToList().AsReadOnly(),
        };
    }

    private static bool IsActive(Memory m) => m.Status == MemoryStatus.Active;

    private async Task<IReadOnlyCollection<ScopedMemory>> ListCoreAsync(string? scope = null, MemoryStatus? status = null)
    {
        var normalized = string.IsNullOrWhiteSpace(scope) ? "merged" : scope.Trim().ToLowerInvariant();

        if (normalized == "project")
        {
            if (_levels.Count == 0)
            {
                return Array.Empty<ScopedMemory>();
            }
            var list = await _levels[0].Service.ListAllAsync();
            if (status.HasValue)
            {
                list = list.Where(m => m.Status == status.Value).ToList();
            }
            return list.Select(m => new ScopedMemory(m, MemoryScopeKind.Project, _levels[0].Scope.Root)).ToList().AsReadOnly();
        }

        if (normalized == "global")
        {
            var globals = await _globalMemoryService.ListAllAsync();
            if (status.HasValue)
            {
                globals = globals.Where(m => m.Status == status.Value).ToList();
            }
            return globals.Select(m => new ScopedMemory(m, MemoryScopeKind.Global, null)).ToList().AsReadOnly();
        }

        if (normalized == "project-local")
        {
            if (_localMemoryService is null)
            {
                return Array.Empty<ScopedMemory>();
            }
            var locals = await _localMemoryService.ListAllAsync();
            if (status.HasValue)
            {
                locals = locals.Where(m => m.Status == status.Value).ToList();
            }
            return locals.Select(m => new ScopedMemory(m, MemoryScopeKind.ProjectLocal, _canonicalRoot)).ToList().AsReadOnly();
        }

        if (normalized is not ("merged" or "all"))
        {
            throw new ArgumentException($"Invalid scope '{scope}'. Valid: project, project-local, global, merged", nameof(scope));
        }

        var localMemories = new List<Memory>();
        if (_localMemoryService is not null)
        {
            var list = await _localMemoryService.ListAllAsync();
            localMemories.AddRange(status.HasValue ? list.Where(m => m.Status == status.Value) : list);
        }
        var levels = new List<MemoryLevel>();
        foreach (var level in _levels)
        {
            var list = await level.Service.ListAllAsync();
            if (status.HasValue)
            {
                list = list.Where(m => m.Status == status.Value).ToList();
            }
            levels.Add(new MemoryLevel(level.Scope.Root, list));
        }
        var globalMemories = await _globalMemoryService.ListAllAsync();
        if (status.HasValue)
        {
            globalMemories = globalMemories.Where(m => m.Status == status.Value).ToList();
        }
        return _memoryMerger.MergeLists(levels, localMemories, _canonicalRoot, globalMemories);
    }

    public async Task<IReadOnlyCollection<ScopedSearchResult>> SearchAsync(string query, string? scope = null, int? limit = null)
    {
        var result = await SearchCoreAsync(query, scope, limit);
        // memory_search: the query text and the hit count, never the hits
        // themselves — the access trail records event detail only (design §4).
        await _memoryAuditRecorder.RecordSearchAsync(query, result.Count);
        return result;
    }

    private async Task<IReadOnlyCollection<ScopedSearchResult>> SearchCoreAsync(string query, string? scope = null, int? limit = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var normalizedScope = string.IsNullOrWhiteSpace(scope) ? "merged" : scope.Trim().ToLowerInvariant();

        IReadOnlyCollection<ScopedSearchResult> merged;
        if (normalizedScope == "project")
        {
            if (_levels.Count == 0)
            {
                merged = Array.Empty<ScopedSearchResult>();
            }
            else
            {
                var results = await _levels[0].Service.SearchAsync(query);
                merged = results.Select(r => new ScopedSearchResult(r.Id, r.Rank, MemoryScopeKind.Project, _levels[0].Scope.Root, r.MatchedVia, r.PorterScore, r.TrigramScore, r.QueryMode)).ToList().AsReadOnly();
            }
        }
        else if (normalizedScope == "global")
        {
            var results = await _globalMemoryService.SearchAsync(query);
            merged = results.Select(r => new ScopedSearchResult(r.Id, r.Rank, MemoryScopeKind.Global, null, r.MatchedVia, r.PorterScore, r.TrigramScore, r.QueryMode)).ToList().AsReadOnly();
        }
        else if (normalizedScope == "project-local")
        {
            if (_localMemoryService is null)
            {
                merged = Array.Empty<ScopedSearchResult>();
            }
            else
            {
                var results = await _localMemoryService.SearchAsync(query);
                merged = results.Select(r => new ScopedSearchResult(r.Id, r.Rank, MemoryScopeKind.ProjectLocal, _canonicalRoot, r.MatchedVia, r.PorterScore, r.TrigramScore, r.QueryMode)).ToList().AsReadOnly();
            }
        }
        else if (normalizedScope is "merged" or "all")
        {
            var localResults = _localMemoryService is null
                ? new List<MemorySearchResult>()
                : (await _localMemoryService.SearchAsync(query)).ToList();
            var levels = new List<SearchResultLevel>();
            foreach (var level in _levels)
            {
                levels.Add(new SearchResultLevel(level.Scope.Root, await level.Service.SearchAsync(query)));
            }
            var globalResults = await _globalMemoryService.SearchAsync(query);
            merged = _memoryMerger.MergeSearchResults(levels, localResults, _canonicalRoot, globalResults);
        }
        else
        {
            throw new ArgumentException($"Invalid scope '{scope}'. Valid: project, project-local, global, merged", nameof(scope));
        }

        if (limit.HasValue && limit.Value > 0 && merged.Count > limit.Value)
        {
            merged = ApplyInterleavedLimit(merged, limit.Value);
        }

        return merged;
    }

    // Round-robin truncation: plain Take(limit) would let a crowded head level
    // starve ancestor/global hits entirely. One slot per level per pass keeps
    // every level with results surfacing (>=1 guaranteed when the limit allows).
    private static IReadOnlyCollection<ScopedSearchResult> ApplyInterleavedLimit(
        IReadOnlyCollection<ScopedSearchResult> merged,
        int limit)
    {
        var groups = new List<List<ScopedSearchResult>>();
        var groupIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in merged)
        {
            var key = item.Scope == MemoryScopeKind.Global
                ? "\u0000global"
                : item.ProjectRoot ?? "\u0000project";
            if (!groupIndex.TryGetValue(key, out var index))
            {
                index = groups.Count;
                groupIndex[key] = index;
                groups.Add([]);
            }
            groups[index].Add(item);
        }

        var selected = new List<ScopedSearchResult>(limit);
        while (selected.Count < limit)
        {
            var addedThisPass = false;
            foreach (var group in groups)
            {
                if (selected.Count >= limit || group.Count == 0)
                {
                    continue;
                }
                selected.Add(group[0]);
                group.RemoveAt(0);
                addedThisPass = true;
            }
            if (!addedThisPass)
            {
                break;
            }
        }
        return selected.AsReadOnly();
    }

    public async Task<ScopedMemory?> UpdateAsync(MemoryReference reference, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var service = ResolveMutationService(reference, out var kind, out var projectRoot);
        if (service is null)
        {
            return null;
        }

        // The before-side of the entry (design §4.2), read before the update
        // writes over it. Best effort: a snapshot read that fails leaves the
        // entry without its before-state, never breaks the update.
        Memory? previous = null;
        try
        {
            previous = await service.GetByIdAsync(reference.Id);
        }
        catch (Exception ex)
        {
            // Same reasoning as the delete path: the storage owns the failure.
            _logger?.LogWarning(ex, "Audit snapshot read before update failed for memory {MemoryId}; before-state not captured", reference.Id);
        }

        var updated = await service.UpdateAsync(reference.Id, content, type, tags, source, status);
        if (updated is null)
        {
            return null;
        }

        var after = new ScopedMemory(updated, kind, projectRoot);
        if (previous is not null)
        {
            await _memoryAuditRecorder.RecordUpdateAsync(new ScopedMemory(previous, kind, projectRoot), after);
        }

        return after;
    }

    public async Task RebuildIndexAsync(string? scope = null)
    {
        var normalized = string.IsNullOrWhiteSpace(scope) ? "merged" : scope.Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "project":
                if (_levels.Count > 0)
                {
                    await _levels[0].Service.RebuildIndexAsync();
                }
                break;
            case "project-local":
                if (_localMemoryService is not null)
                {
                    await _localMemoryService.RebuildIndexAsync();
                }
                break;
            case "global":
                await _globalMemoryService.RebuildIndexAsync();
                break;
            case "merged":
            case "all":
                if (_localMemoryService is not null)
                {
                    await _localMemoryService.RebuildIndexAsync();
                }
                foreach (var level in _levels)
                {
                    await level.Service.RebuildIndexAsync();
                }
                await _globalMemoryService.RebuildIndexAsync();
                break;
            default:
                throw new ArgumentException($"Invalid scope '{scope}'. Valid: project, project-local, global, merged", nameof(scope));
        }
    }

    private IMemoryService ResolveTargetService(string targetProjectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProjectRoot);
        if (_levels.Count == 0)
        {
            throw new ProjectScopeNotInitializedException(_cwd);
        }
        var target = Path.GetFullPath(targetProjectRoot);
        var headRoot = _levels[0].Scope.Root;
        if (string.Equals(headRoot.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return _levels[0].Service;
        }
        var level = _levels.FirstOrDefault(l =>
            string.Equals(l.Scope.Root.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
        if (level is not null)
        {
            return level.Service;
        }
        var dataDir = target.EndsWith(ProjectScope.DataDirectoryName, StringComparison.OrdinalIgnoreCase)
            ? target
            : Path.Combine(target, ProjectScope.DataDirectoryName);
        // Never auto-create a project scope via copy/move: only memory_init_project
        // may create .eling after user consent. SaveAsync would create the
        // directory implicitly, so refuse uninitialized targets here.
        if (!Directory.Exists(dataDir))
        {
            throw new ProjectScopeNotInitializedException(target);
        }
        return new MemoryService(
            new FileSystemMemoryStorage(dataDir),
            new SqliteMemoryIndex(Path.Combine(dataDir, "memory.db")));
    }

    public async Task<ScopedMemory?> CopyToProjectAsync(MemoryReference source, string targetProjectRoot)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProjectRoot);

        IMemoryService sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var copy = new Memory(memory.Type, memory.Content, memory.Tags, memory.Source, memory.Status);
        var targetService = ResolveTargetService(targetProjectRoot);
        var saved = await targetService.SaveAsync(copy);
        var target = new ScopedMemory(saved, MemoryScopeKind.Project, targetProjectRoot);
        await _memoryAuditRecorder.RecordCopiedAsync(MemoryAuditActions.CopyToProject, target);
        return target;
    }

    /// <summary>Resolves the read service for any scope, including project-local.</summary>
    private IMemoryService ResolveSourceService(MemoryReference source) => source.Scope switch
    {
        MemoryScopeKind.ProjectLocal => _localMemoryService ?? throw new InvalidOperationException(
            "Project-local memory is not wired for this workspace."),
        MemoryScopeKind.Project => ResolveProjectLevel(source.ProjectRoot),
        _ => _globalMemoryService,
    };

    public async Task<ScopedMemory?> CopyToGlobalAsync(MemoryReference source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Scope == MemoryScopeKind.Global)
        {
            throw new InvalidOperationException("Source is already Global");
        }

        var sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var copy = new Memory(memory.Type, memory.Content, memory.Tags, memory.Source, memory.Status);
        var saved = await _globalMemoryService.SaveAsync(copy);
        var target = new ScopedMemory(saved, MemoryScopeKind.Global, null);
        // A promote records the source state as its before-side even when the
        // source survives: that row is design §4.2's contract for the promote
        // action, and the source tier is the half of the story the target alone
        // cannot tell.
        await _memoryAuditRecorder.RecordMovedAsync(
            MemoryAuditActions.PromoteToGlobal,
            new ScopedMemory(memory, source.Scope, source.ProjectRoot),
            target);
        return target;
    }

    public async Task<ScopedMemory?> PromoteToGlobalAsync(MemoryReference source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Scope == MemoryScopeKind.Global)
        {
            throw new InvalidOperationException("Source is already Global");
        }

        var sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var copy = new Memory(memory.Type, memory.Content, memory.Tags, memory.Source, memory.Status);
        var saved = await _globalMemoryService.SaveAsync(copy);
        var target = new ScopedMemory(saved, MemoryScopeKind.Global, null);
        await _memoryAuditRecorder.RecordMovedAsync(
            MemoryAuditActions.PromoteToGlobal,
            new ScopedMemory(memory, source.Scope, source.ProjectRoot),
            target);
        return target;
    }

    /// <summary>
    /// Move identity: the moved item keeps its ULID and creation date so the
    /// user's perspective (same item, new tier) survives the tier switch.
    /// Copies intentionally stay fresh (new identity).
    /// </summary>
    private static Memory MoveCopy(Memory source)
        => new(source.Type, source.Content, source.Tags, source.Source, source.Status,
            source.Id, source.CreatedAt, DateTimeOffset.UtcNow);

    public async Task<ScopedMemory?> MoveToProjectAsync(MemoryReference source, string targetProjectRoot)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProjectRoot);
        if (source.Scope == MemoryScopeKind.Project && string.Equals(Path.GetFullPath(source.ProjectRoot ?? ""), Path.GetFullPath(targetProjectRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Source and target project are the same");
        }

        IMemoryService sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var targetService = ResolveTargetService(targetProjectRoot);
        var saved = await targetService.SaveAsync(MoveCopy(memory));
        await sourceService.DeleteAsync(source.Id);

        var target = new ScopedMemory(saved, MemoryScopeKind.Project, targetProjectRoot);
        await _memoryAuditRecorder.RecordMovedAsync(
            MemoryAuditActions.CopyToProject,
            new ScopedMemory(memory, source.Scope, source.ProjectRoot),
            target);
        return target;
    }

    public async Task<ScopedMemory?> MoveToGlobalAsync(MemoryReference source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Scope == MemoryScopeKind.Global)
        {
            throw new InvalidOperationException("Source is already Global");
        }

        var sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var saved = await _globalMemoryService.SaveAsync(MoveCopy(memory));
        await sourceService.DeleteAsync(source.Id);

        var target = new ScopedMemory(saved, MemoryScopeKind.Global, null);
        await _memoryAuditRecorder.RecordMovedAsync(
            MemoryAuditActions.PromoteToGlobal,
            new ScopedMemory(memory, source.Scope, source.ProjectRoot),
            target);
        return target;
    }

    /// <summary>
    /// Copies into this workspace's own project-local shard. Move = copy +
    /// delete source (delete runs only after the copy is confirmed saved, so
    /// an item always survives in exactly one tier).
    /// </summary>
    public async Task<ScopedMemory?> CopyToLocalAsync(MemoryReference source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Scope == MemoryScopeKind.ProjectLocal)
        {
            throw new InvalidOperationException("Source is already project-local");
        }

        var sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var local = LocalOrThrow();
        var copy = new Memory(memory.Type, memory.Content, memory.Tags, memory.Source, memory.Status);
        var saved = await local.SaveAsync(copy);
        return new ScopedMemory(saved, MemoryScopeKind.ProjectLocal, _canonicalRoot);
    }

    public async Task<ScopedMemory?> MoveToLocalAsync(MemoryReference source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Scope == MemoryScopeKind.ProjectLocal)
        {
            throw new InvalidOperationException("Source is already project-local");
        }

        var sourceService = ResolveSourceService(source);
        var memory = await sourceService.GetByIdAsync(source.Id);
        if (memory is null) return null;

        var local = LocalOrThrow();
        var saved = await local.SaveAsync(MoveCopy(memory));
        await sourceService.DeleteAsync(source.Id);
        return new ScopedMemory(saved, MemoryScopeKind.ProjectLocal, _canonicalRoot);
    }
}
