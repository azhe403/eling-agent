namespace Eling.Core.Memory;

public interface IScopedMemoryService
{
    Task<ScopedMemorySaveResult> SaveAsync(Memory memory, string? scope = null);
    Task<ScopedMemory?> GetByIdAsync(MemoryReference reference);
    Task<ScopedMemory?> GetByIdAsync(MemoryId id, string? scope);

    /// <summary>
    /// The memory behind a hit of <see cref="SearchAsync"/>. Unlike
    /// <c>GetByIdAsync</c> it adds no access entry, because the search that
    /// returned the hit is already recorded with its query and result count.
    /// </summary>
    Task<ScopedMemory?> GetSearchHitAsync(ScopedSearchResult hit);

    Task<bool> DeleteAsync(MemoryReference reference);
    Task<IReadOnlyCollection<ScopedMemory>> ListAsync(string? scope = null, MemoryStatus? status = null);

    /// <summary>
    /// The scope's full listing and its active subset, from one read of each
    /// store. Active equals <c>ListAsync(scope, MemoryStatus.Active)</c>, even
    /// when an id is in two levels with different status.
    /// </summary>
    Task<ScopedMemoryListing> ListWithActiveAsync(string? scope = null);
    Task<IReadOnlyCollection<ScopedSearchResult>> SearchAsync(string query, string? scope = null, int? limit = null);
    Task<ScopedMemory?> UpdateAsync(MemoryReference reference, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null);
    Task RebuildIndexAsync(string? scope = null);

    // Copy / Promote between scopes
    Task<ScopedMemory?> CopyToProjectAsync(MemoryReference source, string targetProjectRoot);
    Task<ScopedMemory?> CopyToGlobalAsync(MemoryReference source);
    Task<ScopedMemory?> MoveToProjectAsync(MemoryReference source, string targetProjectRoot);
    Task<ScopedMemory?> MoveToGlobalAsync(MemoryReference source);
    Task<ScopedMemory?> PromoteToGlobalAsync(MemoryReference source);
    Task<ScopedMemory?> CopyToLocalAsync(MemoryReference source);
    Task<ScopedMemory?> MoveToLocalAsync(MemoryReference source);

    // Raw services for isolation checks
    IMemoryService ProjectService { get; }
    IMemoryService GlobalService { get; }
    IMemoryService? LocalService { get; }
    string? ProjectRoot { get; }
    string? CanonicalRoot { get; }

    // Scope-chain surface
    IReadOnlyList<string> ChainRoots { get; }
    bool IsInitialized { get; }
    string Cwd { get; }

    // Ancestor targeting (opt-in; requires this workspace to have its own scope)
    bool HasOwnScope { get; }
    string ResolveAncestorProjectRoot(string projectName);
    Task<ScopedMemorySaveResult> SaveToProjectAsync(Memory memory, string targetProjectRoot);
    Task RebuildProjectIndexAsync(string projectRoot);
}

