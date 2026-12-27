using Eling.Backend.Mcp.Tools;
using Eling.Backend.Scope;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;
using Eling.Core.Scope;

namespace Eling.Backend.Tests;

public sealed class MemoryWriteToolProjectScopeTests : IDisposable
{
    private readonly string _root;
    private DateTimeOffset _now = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);

    public MemoryWriteToolProjectScopeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-write-scope-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception ex) { TestLogs.Log("test cleanup: delete temp dir failed", ex); }
    }

    private JsonProjectScopePolicyStore NewStore()
        => new(new UserScope(_root), () => _now, Path.Combine(_root, "home"));

    [Fact]
    public async Task Save_OnDisabledProject_RoutesToProjectLocalAndFlags()
    {
        var cwd = Path.Combine(_root, "acme");
        var store = NewStore();
        await store.SetProjectAsync(cwd, ProjectScopeDecision.Disabled);
        var scoped = new FakeScopedMemoryService { Cwd = cwd, Initialized = false };

        var response = await new MemoryWriteTool(scoped, policyStore: store).SaveAsync("hello");

        Assert.Equal("project-local", response.Scope);
        Assert.True(response.ProjectScopeDisabled);
        Assert.False(response.InitRequired);
        Assert.Single(scoped.SavedScopes);
        Assert.Equal("project-local", scoped.SavedScopes[0]);
    }

    [Fact]
    public async Task Save_OnEmptyChain_SavesProjectLocal()
    {
        // Since 2026-10-14 the default is project-local: on an empty chain the
        // default save succeeds directly in the local shard — no first attempt
        // at project scope, and no sharing nudge (that moved to explicit
        // scope=project saves, covered below).
        var cwd = Path.Combine(_root, "acme");
        var scoped = new FakeScopedMemoryService { Cwd = cwd, Initialized = false };

        var response = await new MemoryWriteTool(scoped, policyStore: NewStore()).SaveAsync("hello");

        Assert.Equal("created", response.Action);
        Assert.Equal("project-local", response.Scope);
        Assert.False(response.InitRequired);
        Assert.Equal(["project-local"], scoped.SavedScopes);
    }

    [Fact]
    public async Task Save_ExplicitProject_OnEmptyChain_SavesLocalWithInitNote()
    {
        var cwd = Path.Combine(_root, "acme");
        var scoped = new FakeScopedMemoryService { Cwd = cwd, Initialized = false };

        var response = await new MemoryWriteTool(scoped, policyStore: NewStore()).SaveAsync("hello", scope: "project");

        Assert.Equal("created", response.Action);
        Assert.Equal("project-local", response.Scope);
        Assert.False(response.InitRequired);
        Assert.Contains("memory_init_project", response.Note);
        Assert.Equal(["project", "project-local"], scoped.SavedScopes);
    }

    [Fact]
    public async Task Save_ExplicitGlobal_NotFlagged()
    {
        var cwd = Path.Combine(_root, "acme");
        var store = NewStore();
        await store.SetProjectAsync(cwd, ProjectScopeDecision.Disabled);
        var scoped = new FakeScopedMemoryService { Cwd = cwd, Initialized = false };

        var response = await new MemoryWriteTool(scoped, policyStore: store).SaveAsync("hello", scope: "global");

        Assert.Equal("global", response.Scope);
        Assert.False(response.ProjectScopeDisabled);
    }

    private sealed class FakeScopedMemoryService : IScopedMemoryService
    {
        public string Cwd { get; init; } = "";
        public bool Initialized { get; init; }
        public List<string?> SavedScopes { get; } = [];

        public Task<ScopedMemorySaveResult> SaveAsync(Memory memory, string? scope = null)
        {
            SavedScopes.Add(scope);
            var normalized = scope?.Trim().ToLowerInvariant();
            var isGlobal = normalized == "global";
            var isLocal = normalized == "project-local";
            if (!isGlobal && !isLocal && !Initialized)
            {
                throw new ProjectScopeNotInitializedException(Cwd);
            }

            var kind = isGlobal ? MemoryScopeKind.Global
                : isLocal ? MemoryScopeKind.ProjectLocal
                : MemoryScopeKind.Project;
            var saved = new ScopedMemory(memory, kind, isGlobal ? null : Cwd);
            return Task.FromResult(new ScopedMemorySaveResult(saved, SaveAction.Created));
        }

        public IMemoryService ProjectService => null!;
        public IMemoryService GlobalService => null!;
        public IMemoryService? LocalService => null;
        public string? ProjectRoot => Cwd;
        public string? CanonicalRoot => null;
        public IReadOnlyList<string> ChainRoots => [];
        public bool IsInitialized => Initialized;
        public bool HasOwnScope => Initialized;

        public Task RebuildIndexAsync(string? scope = null) => Task.CompletedTask;
        public Task RebuildProjectIndexAsync(string projectRoot) => Task.CompletedTask;

        public string ResolveAncestorProjectRoot(string projectName) => throw new NotImplementedException();
        public Task<ScopedMemorySaveResult> SaveToProjectAsync(Memory memory, string targetProjectRoot) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetByIdAsync(MemoryReference reference) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetByIdAsync(MemoryId id, string? scope) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetSearchHitAsync(ScopedSearchResult hit) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(MemoryReference reference) => throw new NotImplementedException();
        public Task<IReadOnlyCollection<ScopedMemory>> ListAsync(string? scope = null, MemoryStatus? status = null) => throw new NotImplementedException();
        public Task<ScopedMemoryListing> ListWithActiveAsync(string? scope = null) => throw new NotImplementedException();
        public Task<IReadOnlyCollection<ScopedSearchResult>> SearchAsync(string query, string? scope = null, int? limit = null) => throw new NotImplementedException();
        public Task<ScopedMemory?> UpdateAsync(MemoryReference reference, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null) => throw new NotImplementedException();
        public Task<ScopedMemory?> CopyToProjectAsync(MemoryReference source, string targetProjectRoot) => throw new NotImplementedException();
        public Task<ScopedMemory?> CopyToGlobalAsync(MemoryReference source) => throw new NotImplementedException();
        public Task<ScopedMemory?> MoveToProjectAsync(MemoryReference source, string targetProjectRoot) => throw new NotImplementedException();
        public Task<ScopedMemory?> MoveToGlobalAsync(MemoryReference source) => throw new NotImplementedException();
        public Task<ScopedMemory?> PromoteToGlobalAsync(MemoryReference source) => throw new NotImplementedException();
        public Task<ScopedMemory?> CopyToLocalAsync(MemoryReference source) => throw new NotImplementedException();
        public Task<ScopedMemory?> MoveToLocalAsync(MemoryReference source) => throw new NotImplementedException();
    }
}
