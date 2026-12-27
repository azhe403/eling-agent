using Eling.Backend.Mcp;
using Eling.Backend.Mcp.Tools;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;
using Eling.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace Eling.Backend.Tests;

/// <summary>
/// Tests for the canonical MCP memory tool surface. After the
/// Host+Dashboard+Mcp+Application → Core+Backend consolidation, the single
/// MemoryTools class was split into MemoryWriteTool / MemoryReadTool /
/// MemoryIndexTool, with an optional scope parameter (project / global /
/// merged). Tests below exercise each method directly with a fake service
/// so the scope-routing branches stay isolated from the runtime registry.
/// </summary>
public class MemoryToolsTests
{
    private sealed class FakeMemoryService : IMemoryService
    {
        public readonly Dictionary<MemoryId, Memory> Items = new();
        public readonly List<MemorySearchResult> SearchResults = new();
        public string? LastSearchQuery;
        public bool RebuildIndexCalled;

        public Task<MemorySaveResult> SaveAsync(Memory memory)
        {
            var action = Items.ContainsKey(memory.Id) ? SaveAction.Updated : SaveAction.Created;
            Items[memory.Id] = memory;
            return Task.FromResult(new MemorySaveResult(memory, action));
        }

        public Task<Memory?> GetByIdAsync(MemoryId id) => Task.FromResult(Items.GetValueOrDefault(id));

        public Task<Memory?> UpdateAsync(MemoryId id, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null)
        {
            if (!Items.TryGetValue(id, out var existing))
            {
                return Task.FromResult<Memory?>(null);
            }

            var updated = new Memory(
                type ?? existing.Type,
                content ?? existing.Content,
                tags ?? existing.Tags.ToArray(),
                source ?? existing.Source,
                status ?? existing.Status,
                existing.Id,
                existing.CreatedAt,
                DateTimeOffset.UtcNow);

            Items[id] = updated;
            return Task.FromResult<Memory?>(updated);
        }

        public Task<bool> DeleteAsync(MemoryId id) => Task.FromResult(Items.Remove(id));

        public Task<IReadOnlyCollection<Memory>> ListAllAsync() =>
            Task.FromResult<IReadOnlyCollection<Memory>>(Items.Values.ToList());

        public Task<IReadOnlyCollection<MemorySearchResult>> SearchAsync(string query)
        {
            LastSearchQuery = query;
            return Task.FromResult<IReadOnlyCollection<MemorySearchResult>>(SearchResults);
        }

        public Task RebuildIndexAsync()
        {
            RebuildIndexCalled = true;
            return Task.CompletedTask;
        }
    }

    // ---------- MemoryWriteTool.SaveAsync ----------

    [Fact]
    public async Task SaveAsync_WithValidInputs_SavesAndReturnsMemory()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        var response = await tool.SaveAsync(
            content: "Architecture decision on MCP",
            type: "decision",
            tags: new[] { "architecture", "mcp" },
            source: "meeting-1");

        Assert.NotNull(response);
        Assert.Equal("Architecture decision on MCP", response.Content);
        Assert.Equal(MemoryType.Decision, response.Type);
        Assert.Equal(new[] { "architecture", "mcp" }, response.Tags);
        Assert.Equal("meeting-1", response.Source);
        Assert.Single(service.Items);
    }

    [Fact]
    public async Task SaveAsync_WithNearMatches_ReturnsPopulatedNearMatchesDto()
    {
        var service = new FakeMemoryService();
        var matchId = MemoryId.NewId();
        var tool = new MemoryWriteTool(new FakeNearMatchMemoryService(matchId));

        var response = await tool.SaveAsync(content: "Architecture decision on MCP");

        Assert.NotNull(response);
        Assert.NotNull(response.NearMatches);
        Assert.Single(response.NearMatches);
        var match = response.NearMatches.First();
        Assert.Equal(matchId, match.Id);
        Assert.Equal("Existing preview", match.ContentPreview);
        Assert.Equal(0.65, match.Score);
    }

    private sealed class FakeNearMatchMemoryService : IMemoryService
    {
        private readonly MemoryId _matchId;

        public FakeNearMatchMemoryService(MemoryId matchId) => _matchId = matchId;

        public Task<MemorySaveResult> SaveAsync(Memory memory)
        {
            var matches = new List<MemoryNearMatch>
            {
                new(_matchId, "Existing preview", 0.65, MemoryType.Decision, ["arch"])
            };
            return Task.FromResult(new MemorySaveResult(memory, SaveAction.Created, null, matches));
        }

        public Task<Memory?> GetByIdAsync(MemoryId id) => Task.FromResult<Memory?>(null);
        public Task<Memory?> UpdateAsync(MemoryId id, string? content = null, MemoryType? type = null, string[]? tags = null, string? source = null, MemoryStatus? status = null) => Task.FromResult<Memory?>(null);
        public Task<bool> DeleteAsync(MemoryId id) => Task.FromResult(false);
        public Task<IReadOnlyCollection<Memory>> ListAllAsync() => Task.FromResult<IReadOnlyCollection<Memory>>([]);
        public Task<IReadOnlyCollection<MemorySearchResult>> SearchAsync(string query) => Task.FromResult<IReadOnlyCollection<MemorySearchResult>>([]);
        public Task RebuildIndexAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task SaveAsync_WithDefaultType_UsesFactType()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        var response = await tool.SaveAsync(content: "Just some fact");

        Assert.NotNull(response);
        Assert.Equal(MemoryType.Fact, response.Type);
    }

    [Fact]
    public async Task SaveAsync_WithInvalidType_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.SaveAsync("content", type: "invalid-type"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task SaveAsync_WithEmptyContent_ThrowsArgumentException(string? content)
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.SaveAsync(content!));
    }

    // ---------- MemoryReadTool.GetByIdAsync ----------

    [Fact]
    public async Task GetByIdAsync_WhenFound_ReturnsMemory()
    {
        var service = new FakeMemoryService();
        var memory = new Memory(MemoryType.Fact, "Hello world");
        service.Items[memory.Id] = memory;
        var tool = new MemoryReadTool(service);

        var result = await tool.GetByIdAsync(memory.Id.ToString());

        Assert.NotNull(result.Single);
        Assert.Equal(memory.Id.ToString(), result.Single!.Id);
        Assert.Equal("Hello world", result.Single.Content);
    }

    [Fact]
    public async Task GetByIdAsync_WhenNotFound_ReturnsNull()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);
        var missingId = MemoryId.NewId().ToString();

        var result = await tool.GetByIdAsync(missingId);

        Assert.Null(result.Single);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task GetByIdAsync_WithEmptyId_ThrowsArgumentException(string? id)
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetByIdAsync(id!));
    }

    [Fact]
    public async Task GetByIdAsync_WithInvalidId_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetByIdAsync("not-a-valid-ulid"));
    }

    // ---------- MemoryReadTool.GetByIdAsync (multi-id) ----------

    [Fact]
    public async Task GetByIdAsync_WithIds_MixedFoundAndNotFound_ReturnsPerIdResults()
    {
        var service = new FakeMemoryService();
        var found = new Memory(MemoryType.Fact, "present");
        var missing = MemoryId.NewId();
        service.Items[found.Id] = found;
        var tool = new MemoryReadTool(service);

        var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), missing.ToString() });

        Assert.NotNull(result.Batch);
        Assert.Equal(2, result.Batch!.Results.Count);
        Assert.True(result.Batch.Results[0].Found);
        Assert.Equal(found.Id.ToString(), result.Batch.Results[0].Id);
        Assert.False(result.Batch.Results[1].Found);
        Assert.Contains(missing.ToString(), result.Batch.NotFound);
    }

    [Fact]
    public async Task GetByIdAsync_WithIds_ContainsMalformedId_MalformedIsErrorEntry()
    {
        var service = new FakeMemoryService();
        var found = new Memory(MemoryType.Fact, "present");
        service.Items[found.Id] = found;
        var tool = new MemoryReadTool(service);

        var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), "not-a-valid-ulid" });

        Assert.Contains("not-a-valid-ulid", result.Batch!.Errors);
        Assert.Single(result.Batch.Results, r => r.Found);
    }

    [Fact]
    public async Task GetByIdAsync_WithDuplicateIds_EvaluatesOncePerUnique()
    {
        var service = new FakeMemoryService();
        var found = new Memory(MemoryType.Fact, "present");
        service.Items[found.Id] = found;
        var tool = new MemoryReadTool(service);

        var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), found.Id.ToString() });

        Assert.Equal(2, result.Batch!.Results.Count);
        Assert.All(result.Batch.Results, r => Assert.True(r.Found));
    }

    [Fact]
    public async Task GetByIdAsync_IdAndIdsBothProvided_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);
        var someId = MemoryId.NewId().ToString();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            tool.GetByIdAsync(id: someId, ids: new[] { someId }));
    }

    [Fact]
    public async Task GetByIdAsync_Over50Ids_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);
        var ids = Enumerable.Repeat(MemoryId.NewId().ToString(), 51).ToList();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            tool.GetByIdAsync(ids: ids));
    }

    [Fact]
    public async Task GetByIdAsync_WithoutIds_SinglePathUnchanged()
    {
        var service = new FakeMemoryService();
        var found = new Memory(MemoryType.Fact, "present");
        service.Items[found.Id] = found;
        var tool = new MemoryReadTool(service);

        var result = await tool.GetByIdAsync(found.Id.ToString());

        Assert.NotNull(result.Single);
        Assert.Equal(found.Id.ToString(), result.Single!.Id);
    }

    // ---------- MemoryWriteTool.DeleteAsync ----------

    [Fact]
    public async Task DeleteAsync_WhenFound_ReturnsTrueAndRemoves()
    {
        var service = new FakeMemoryService();
        var memory = new Memory(MemoryType.Fact, "To delete");
        service.Items[memory.Id] = memory;
        var tool = new MemoryWriteTool(service);

        var result = await tool.DeleteAsync(memory.Id.ToString());

        Assert.True(result.Single);
        Assert.Empty(service.Items);
    }

    [Fact]
    public async Task DeleteAsync_WhenNotFound_ReturnsFalse()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);
        var missingId = MemoryId.NewId().ToString();

        var result = await tool.DeleteAsync(missingId);

        Assert.False(result.Single);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task DeleteAsync_WithEmptyId_ThrowsArgumentException(string? id)
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.DeleteAsync(id!));
    }

    [Fact]
    public async Task DeleteAsync_WithInvalidId_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryWriteTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.DeleteAsync("not-a-valid-ulid"));
    }

    // ---------- MemoryWriteTool.DeleteAsync (multi-id) ----------

    private sealed class CountingNotifier : IMemoryChangeNotifier
    {
        public int NotifyCount { get; private set; }

        public Task NotifyAsync(string reason = "mutation", CancellationToken cancellationToken = default)
        {
            NotifyCount++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task DeleteAsync_WithIds_MixedDeletedAndMissing_ReturnsPerIdResults()
    {
        var service = new FakeMemoryService();
        var present = new Memory(MemoryType.Fact, "to delete");
        var missing = MemoryId.NewId();
        service.Items[present.Id] = present;
        var tool = new MemoryWriteTool(service);

        var result = await tool.DeleteAsync(ids: new[] { present.Id.ToString(), missing.ToString() });

        Assert.NotNull(result.Batch);
        Assert.True(result.Batch!.Results[0].Deleted);
        Assert.False(result.Batch.Results[1].Deleted);
        Assert.Contains(missing.ToString(), result.Batch.NotDeleted);
        Assert.Empty(service.Items);
    }

    [Fact]
    public async Task DeleteAsync_WithIds_NoneDeleted_SkipsNotifyAndRebuild()
    {
        var service = new FakeMemoryService();
        var notifier = new CountingNotifier();
        var tool = new MemoryWriteTool(service, notifier: notifier);
        var missing = MemoryId.NewId();

        var result = await tool.DeleteAsync(ids: new[] { missing.ToString() });

        Assert.False(result.Batch!.IndexRebuilt);
        Assert.Empty(result.Batch.Deleted);
        Assert.Equal(0, notifier.NotifyCount);
        Assert.False(service.RebuildIndexCalled);
    }

    [Fact]
    public async Task DeleteAsync_WithIds_AtLeastOneDeleted_NotifyAndRebuildExactlyOnce()
    {
        var service = new FakeMemoryService();
        var notifier = new CountingNotifier();
        var a = new Memory(MemoryType.Fact, "a");
        var b = new Memory(MemoryType.Fact, "b");
        service.Items[a.Id] = a;
        service.Items[b.Id] = b;
        var tool = new MemoryWriteTool(service, notifier: notifier);

        var result = await tool.DeleteAsync(ids: new[] { a.Id.ToString(), b.Id.ToString() });

        Assert.Equal(1, notifier.NotifyCount);
        Assert.True(service.RebuildIndexCalled);
        Assert.Equal(2, result.Batch!.Deleted.Count);
    }

    [Fact]
    public async Task DeleteAsync_WithIds_MalformedIdIsErrorEntry()
    {
        var service = new FakeMemoryService();
        var a = new Memory(MemoryType.Fact, "a");
        service.Items[a.Id] = a;
        var tool = new MemoryWriteTool(service);

        var result = await tool.DeleteAsync(ids: new[] { a.Id.ToString(), "not-a-valid-ulid" });

        Assert.NotNull(result.Batch!.Results.Single(r => r.Id == "not-a-valid-ulid").Error);
        Assert.True(result.Batch.Results.Single(r => r.Id == a.Id.ToString()).Deleted);
    }

    [Fact]
    public async Task DeleteAsync_WithIds_NotInRequestedScope_FallsBackAcrossTiersAndReportsScope()
    {
        var scoped = new GlobalOnlyDeleteService();
        var tool = new MemoryWriteTool(scoped);
        var id = MemoryId.NewId().ToString();

        var result = await tool.DeleteAsync(ids: new[] { id }, scope: "project");

        Assert.True(result.Batch!.Results[0].Deleted);
        Assert.Equal("global", result.Batch.Results[0].Scope);
        Assert.Equal(new[] { MemoryScopeKind.Project, MemoryScopeKind.ProjectLocal, MemoryScopeKind.Global }, scoped.TriedScopes);
    }

    private sealed class GlobalOnlyDeleteService : IScopedMemoryService
    {
        public readonly List<MemoryScopeKind> TriedScopes = [];

        public string Cwd => "C:\\fake\\project";
        public bool Initialized => true;
        public IMemoryService ProjectService => null!;
        public IMemoryService GlobalService => null!;
        public IMemoryService? LocalService => null;
        public string? ProjectRoot => Cwd;
        public string? CanonicalRoot => null;
        public IReadOnlyList<string> ChainRoots => [];
        public bool IsInitialized => Initialized;
        public bool HasOwnScope => Initialized;

        public Task<bool> DeleteAsync(MemoryReference reference)
        {
            TriedScopes.Add(reference.Scope);
            return Task.FromResult(reference.Scope == MemoryScopeKind.Global);
        }

        public Task RebuildIndexAsync(string? scope = null) => Task.CompletedTask;
        public Task RebuildProjectIndexAsync(string projectRoot) => Task.CompletedTask;

        public string ResolveAncestorProjectRoot(string projectName) => throw new NotImplementedException();
        public Task<ScopedMemorySaveResult> SaveAsync(Memory memory, string? scope = null) => throw new NotImplementedException();
        public Task<ScopedMemorySaveResult> SaveToProjectAsync(Memory memory, string targetProjectRoot) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetByIdAsync(MemoryReference reference) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetByIdAsync(MemoryId id, string? scope) => throw new NotImplementedException();
        public Task<ScopedMemory?> GetSearchHitAsync(ScopedSearchResult hit) => throw new NotImplementedException();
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

    // ---------- MemoryReadTool.ListAsync ----------

    [Fact]
    public async Task ListAsync_WithActive_FiltersActiveMemories()
    {
        var service = new FakeMemoryService();
        var active = new Memory(MemoryType.Fact, "active", status: MemoryStatus.Active);
        var archived = new Memory(MemoryType.Fact, "archived", status: MemoryStatus.Archived);
        service.Items[active.Id] = active;
        service.Items[archived.Id] = archived;
        var tool = new MemoryReadTool(service);

        var list = await tool.ListAsync(status: "active");

        Assert.Single(list);
        Assert.Equal(active.Id.ToString(), list.First().Id);
    }

    [Fact]
    public async Task ListAsync_WithAll_ReturnsAllMemories()
    {
        var service = new FakeMemoryService();
        var active = new Memory(MemoryType.Fact, "active", status: MemoryStatus.Active);
        var archived = new Memory(MemoryType.Fact, "archived", status: MemoryStatus.Archived);
        service.Items[active.Id] = active;
        service.Items[archived.Id] = archived;
        var tool = new MemoryReadTool(service);

        var list = await tool.ListAsync(status: "all");

        Assert.Equal(2, list.Count);
    }

    [Fact]
    public async Task ListAsync_WithArchived_ReturnsArchivedOnly()
    {
        var service = new FakeMemoryService();
        var active = new Memory(MemoryType.Fact, "active", status: MemoryStatus.Active);
        var archived = new Memory(MemoryType.Fact, "archived", status: MemoryStatus.Archived);
        service.Items[active.Id] = active;
        service.Items[archived.Id] = archived;
        var tool = new MemoryReadTool(service);

        var list = await tool.ListAsync(status: "archived");

        Assert.Single(list);
        Assert.Equal(archived.Id.ToString(), list.First().Id);
    }

    [Fact]
    public async Task ListAsync_WithInvalidStatus_ThrowsArgumentException()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.ListAsync(status: "unknown-status"));
    }

    // ---------- MemoryReadTool.SearchAsync ----------

    [Fact]
    public async Task SearchAsync_WithValidQuery_ReturnsResults()
    {
        var service = new FakeMemoryService();
        var id1 = MemoryId.NewId();
        var id2 = MemoryId.NewId();
        service.SearchResults.Add(new MemorySearchResult(id1, 1.5));
        service.SearchResults.Add(new MemorySearchResult(id2, 0.8));
        var tool = new MemoryReadTool(service);

        var results = await tool.SearchAsync("architecture");

        Assert.Equal(2, results.Count);
        Assert.Equal("architecture", service.LastSearchQuery);
    }

    [Fact]
    public async Task SearchAsync_WithLimit_LimitsResults()
    {
        var service = new FakeMemoryService();
        for (var i = 0; i < 5; i++)
        {
            service.SearchResults.Add(new MemorySearchResult(MemoryId.NewId(), i + 1));
        }
        var tool = new MemoryReadTool(service);

        var results = await tool.SearchAsync("query", limit: 2);

        Assert.Equal(2, results.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task SearchAsync_WithEmptyQuery_ThrowsArgumentException(string? query)
    {
        var service = new FakeMemoryService();
        var tool = new MemoryReadTool(service);

        await Assert.ThrowsAsync<ArgumentException>(() => tool.SearchAsync(query!));
    }

    // ---------- Ancestor targeting (project parameter) ----------

    private static readonly string ChildRoot = OperatingSystem.IsWindows() ? @"C:\work\acme\integrations\payments" : "/work/acme/integrations/payments";
    private static readonly string ParentRoot = OperatingSystem.IsWindows() ? @"C:\work\acme\integrations" : "/work/acme/integrations";

    private static (MemoryWriteTool Write, MemoryReadTool Read, MemoryPromoteTool Promote, FakeMemoryService Child, FakeMemoryService Parent, FakeMemoryService Global) BuildScopedTools()
    {
        var child = new FakeMemoryService();
        var parent = new FakeMemoryService();
        var global = new FakeMemoryService();
        var scoped = new ScopedMemoryService(
            [
                new ProjectLevel(new ProjectScope(ChildRoot), child),
                new ProjectLevel(new ProjectScope(ParentRoot), parent)
            ],
            global,
            new MemoryScopePolicy(),
            new MemoryMerger(),
            ChildRoot);
        return (
            new MemoryWriteTool(scoped),
            new MemoryReadTool(scoped),
            new MemoryPromoteTool(scoped),
            child,
            parent,
            global);
    }

    [Fact]
    public async Task SaveAsync_WithProjectTarget_WritesToAncestor()
    {
        var (write, _, _, child, parent, _) = BuildScopedTools();

        var response = await write.SaveAsync("parent rule", scope: "project", project: "integrations");

        Assert.NotNull(response);
        Assert.Equal("project", response.Scope);
        Assert.Single(parent.Items);
        Assert.Empty(child.Items);
        Assert.True(parent.RebuildIndexCalled);
    }

    [Fact]
    public async Task SaveAsync_WithProjectTarget_GlobalScope_Throws()
    {
        var (write, _, _, _, _, _) = BuildScopedTools();

        await Assert.ThrowsAsync<ArgumentException>(
            () => write.SaveAsync("x", scope: "global", project: "integrations"));
    }

    [Fact]
    public async Task SaveAsync_WithProjectTarget_DefaultLocalScope_Throws()
    {
        var (write, _, _, _, _, _) = BuildScopedTools();

        // Since 2026-10-14 the default scope is project-local, and sharing
        // must be deliberate: ancestor targeting requires explicit scope=project.
        await Assert.ThrowsAsync<ArgumentException>(
            () => write.SaveAsync("x", project: "integrations"));
    }

    [Fact]
    public async Task SaveAsync_WithProjectTarget_UnknownProject_Throws()
    {
        var (write, _, _, _, _, _) = BuildScopedTools();

        await Assert.ThrowsAsync<InvalidProjectTargetException>(
            () => write.SaveAsync("x", scope: "project", project: "nope"));
    }

    [Fact]
    public async Task GetByIdAsync_WithProjectTarget_ReadsAncestor()
    {
        var (_, read, _, child, parent, _) = BuildScopedTools();
        var memory = new Memory(MemoryType.Fact, "parent mem");
        parent.Items[memory.Id] = memory;

        var result = await read.GetByIdAsync(memory.Id.ToString(), project: "integrations");

        Assert.NotNull(result.Single);
        Assert.Equal("parent mem", result.Single!.Content);
        Assert.Empty(child.Items);
    }

    [Fact]
    public async Task DeleteAsync_WithProjectTarget_DeletesAncestor()
    {
        var (write, _, _, child, parent, _) = BuildScopedTools();
        var memory = new Memory(MemoryType.Fact, "parent mem");
        parent.Items[memory.Id] = memory;

        var deleted = await write.DeleteAsync(memory.Id.ToString(), project: "integrations");

        Assert.True(deleted.Single);
        Assert.Empty(parent.Items);
        Assert.Empty(child.Items);
        Assert.True(parent.RebuildIndexCalled);
    }

    [Fact]
    public async Task CopyToProjectAsync_WithProjectTarget_CopiesToAncestor()
    {
        var (_, _, promote, child, parent, global) = BuildScopedTools();
        var memory = new Memory(MemoryType.Fact, "shared");
        global.Items[memory.Id] = memory;

        var result = await promote.CopyToProjectAsync(
            memory.Id.ToString(), sourceScope: "global", project: "integrations");

        Assert.NotNull(result);
        Assert.Single(parent.Items);
        Assert.Empty(child.Items);
        Assert.True(parent.RebuildIndexCalled);
    }

    // ---------- MemoryIndexTool.RebuildIndexAsync ----------

    [Fact]
    public async Task RebuildIndexAsync_InvokesServiceRebuild()
    {
        var service = new FakeMemoryService();
        var tool = new MemoryIndexTool(service);

        await tool.RebuildIndexAsync();

        Assert.True(service.RebuildIndexCalled);
    }

    // ---------- Service registration / server instructions ----------

    [Fact]
    public void AddElingMcpServer_ConfiguresCanonicalSourceInstructions()
    {
        var services = new ServiceCollection();
        services.AddElingMcpServerStdio();
        var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;

        Assert.NotNull(options.ServerInstructions);
        Assert.NotEmpty(ServerInstructions.Sections);
        Assert.Equal(string.Join("\n\n", ServerInstructions.Sections), options.ServerInstructions);
        Assert.Contains(".eling/memories/", options.ServerInstructions);
        Assert.Contains("canonical", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".gitignore", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("confirm with the user", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Recall (MUST DO)", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("first turn", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("BROAD topic set", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("stats.recallCount", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("standingMemories", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("recallSummary", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Save (MUST DO)", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NEVER a fragment of the user's message", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("stranger test", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Scope - you choose it", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Skills (workflows)", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("skill_search", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("skill_save", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("proposal-first", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only temporary", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("left as it is", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("up front", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("before the work starts", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("for this run", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EVERY incoming request", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("including one-word commands", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("the scoping signal is the description, never the name", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("the most specific", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("load queue", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            options.ServerInstructions.IndexOf("Skills (workflows)", StringComparison.OrdinalIgnoreCase) is var skillsIndex and >= 0
            && options.ServerInstructions.IndexOf("Codebase:", StringComparison.OrdinalIgnoreCase) is var codebaseIndex and >= 0
            && skillsIndex < codebaseIndex);
        Assert.Contains("Codebase", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("codebase_index", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("codebase_search", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Commit lease", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MANDATORY", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("no exceptions", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("immediately before `git commit`", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("commit_lease", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("commit_release", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("On a FAILED attempt, unstage YOUR OWN staged files before releasing", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Never unstage files staged by another session", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("commit_wait", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("staged_without_lease", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Docs (living docs)", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("created during a session", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("update that doc", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Eling update:", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Update Eling to the latest release (Recommended)", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Check the latest version", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("'Do nothing' (close with no changes)", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("unified catalog", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no ownership or location tier", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("managed or external", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("targeted change", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("file_edit", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ambiguous command requests:", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("first identify the possible actions", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("2-5 concrete, mutually exclusive options", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("recommend one", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("`question`", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Run nothing for that request", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("execute exactly the chosen option", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("do not switch to another action without asking", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Clear requests need no menu", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("never offer a guardrail violation", options.ServerInstructions, StringComparison.Ordinal);
        Assert.True(
            options.ServerInstructions.IndexOf("Ambiguous command requests:", StringComparison.Ordinal)
                < options.ServerInstructions.IndexOf("Eling update:", StringComparison.Ordinal));
    }
}