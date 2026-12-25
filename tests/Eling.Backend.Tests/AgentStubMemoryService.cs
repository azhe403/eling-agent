using Eling.Core.Memory;

namespace Eling.Backend.Tests;

/// <summary>An empty memory store, for turns whose tests are not about memory.</summary>
internal sealed class AgentStubMemoryService : IMemoryService
{
    public Task<MemorySaveResult> SaveAsync(Memory memory) => Task.FromResult(new MemorySaveResult(memory, SaveAction.Created));

    public Task<Memory?> GetByIdAsync(MemoryId id) => Task.FromResult<Memory?>(null);

    public Task<Memory?> UpdateAsync(MemoryId id, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null) =>
        Task.FromResult<Memory?>(null);

    public Task<bool> DeleteAsync(MemoryId id) => Task.FromResult(false);

    public Task<IReadOnlyCollection<Memory>> ListAllAsync() => Task.FromResult<IReadOnlyCollection<Memory>>([]);

    public Task<IReadOnlyCollection<MemorySearchResult>> SearchAsync(string query) =>
        Task.FromResult<IReadOnlyCollection<MemorySearchResult>>([]);

    public Task RebuildIndexAsync() => Task.CompletedTask;
}
