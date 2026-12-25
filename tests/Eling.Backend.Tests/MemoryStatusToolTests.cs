using Eling.Backend.Mcp;
using Eling.Backend.Mcp.Tools;
using Eling.Core;
using Eling.Core.Intention;
using Eling.Core.Memory;
using Eling.Core.Memory.Serialization;
using Eling.Core.Recall;
using Eling.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>
/// memory_set_status against real storage: only the status changes, recall
/// follows it, and every id gets its own answer.
/// </summary>
public sealed class MemoryStatusToolTests : IDisposable
{
    private readonly string _root;
    private readonly string _parent;
    private readonly string _child;
    private readonly IScopedMemoryService _scopedMemoryService;
    private readonly MemoryStatusTool _memoryStatusTool;
    private readonly ServiceProvider _serviceProvider;

    public MemoryStatusToolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-status-" + Guid.NewGuid().ToString("N")[..8]);
        _parent = Path.Combine(_root, "parent");
        _child = Path.Combine(_parent, "child");
        Directory.CreateDirectory(Path.Combine(_parent, ".eling"));
        Directory.CreateDirectory(Path.Combine(_child, ".eling"));
        _serviceProvider = BuildProvider(_child);
        _scopedMemoryService = _serviceProvider.GetRequiredService<IScopedMemoryService>();
        _memoryStatusTool = new MemoryStatusTool(_scopedMemoryService);
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (Exception ex) { TestLogs.Log("test cleanup: delete status root failed", ex); }
    }

    private ServiceProvider BuildProvider(string cwd)
    {
        var userRoot = Path.Combine(_root, "user-scope");
        Directory.CreateDirectory(userRoot);
        var services = new ServiceCollection();
        services.AddElingCoreServices(ScopeChain.Discover(cwd), new UserScope(userRoot));
        return services.BuildServiceProvider();
    }

    private async Task<Memory> SaveAsync(string content, string scope)
        => (await _scopedMemoryService.SaveAsync(new Memory(MemoryType.Decision, content, ["alpha", "beta"], "origin"), scope)).Memory;

    [Theory]
    [InlineData("project-local")]
    [InlineData("project")]
    [InlineData("global")]
    public async Task ChangesOnlyTheStatus_InWhicheverScopeHoldsTheMemory(string scope)
    {
        var saved = await SaveAsync("deploys go through the blue pipeline", scope);

        var response = await _memoryStatusTool.SetStatusAsync("superseded", saved.Id.ToString());

        var item = Assert.Single(response.Results);
        Assert.True(item.Changed);
        Assert.Equal("Active", item.PreviousStatus);
        Assert.Equal("Superseded", item.Status);
        Assert.Equal(scope, item.Scope);
        Assert.Null(item.Error);

        var stored = (await _scopedMemoryService.GetByIdAsync(saved.Id, scope))!.Memory;
        Assert.Equal(MemoryStatus.Superseded, stored.Status);
        Assert.Equal(saved.Content, stored.Content);
        Assert.Equal(saved.Type, stored.Type);
        Assert.Equal(saved.Tags, stored.Tags);
        Assert.Equal(saved.Source, stored.Source);
        Assert.Equal(saved.CreatedAt, stored.CreatedAt);
    }

    [Theory]
    [InlineData("superseded")]
    [InlineData("archived")]
    public async Task RetiredMemoryLeavesRecall_AndActiveBringsItBack(string retired)
    {
        var saved = await SaveAsync("deploys go through the blue pipeline", "global");

        await _memoryStatusTool.SetStatusAsync(retired, saved.Id.ToString());
        Assert.False(await IsRecalledAsync(saved.Id));

        await _memoryStatusTool.SetStatusAsync("active", saved.Id.ToString());
        Assert.True(await IsRecalledAsync(saved.Id));
    }

    private async Task<bool> IsRecalledAsync(MemoryId id)
    {
        var recallService = new RecallService((ScopedMemoryService)_scopedMemoryService, new NoopIntentionStorage());
        var recall = await recallService.RecallAsync(new RecallContext(["pipeline"], null, null));
        return recall.RecallMemories.Any(hit => hit.Memory.Id == id);
    }

    [Fact]
    public async Task SameStatus_IsNotRewritten()
    {
        var saved = await SaveAsync("deploys go through the blue pipeline", "global");
        var before = (await _scopedMemoryService.GetByIdAsync(saved.Id, "global"))!.Memory.UpdatedAt;

        var response = await _memoryStatusTool.SetStatusAsync("active", saved.Id.ToString());

        Assert.Equal(0, response.ChangedCount);
        Assert.False(Assert.Single(response.Results).Changed);
        Assert.Null(response.Results[0].Error);
        Assert.Equal(before, (await _scopedMemoryService.GetByIdAsync(saved.Id, "global"))!.Memory.UpdatedAt);
    }

    [Fact]
    public async Task Batch_ReportsEachIdInOrder()
    {
        var first = await SaveAsync("deploys go through the blue pipeline", "global");
        var second = await SaveAsync("invoices are numbered per calendar year", "project");
        var missing = MemoryId.NewId().ToString();

        var response = await _memoryStatusTool.SetStatusAsync(
            "Archived",
            ids: [first.Id.ToString(), "not-a-ulid", missing, second.Id.ToString()]);

        Assert.Equal(2, response.ChangedCount);
        Assert.Equal([first.Id.ToString(), "not-a-ulid", missing, second.Id.ToString()], response.Results.Select(item => item.Id));
        Assert.Equal([true, false, false, true], response.Results.Select(item => item.Changed));
        Assert.NotNull(response.Results[1].Error);
        Assert.Contains("Not found", response.Results[2].Error);
    }

    [Fact]
    public async Task ExplicitScope_IsTheOnlyOneSearched()
    {
        var saved = await SaveAsync("deploys go through the blue pipeline", "global");

        var response = await _memoryStatusTool.SetStatusAsync("archived", saved.Id.ToString(), scope: "project");

        Assert.Contains("Not found", Assert.Single(response.Results).Error);
        Assert.Equal(MemoryStatus.Active, (await _scopedMemoryService.GetByIdAsync(saved.Id, "global"))!.Memory.Status);
    }

    [Fact]
    public async Task AncestorMemory_NeedsTheProjectName()
    {
        using var parentProvider = BuildProvider(_parent);
        var parentService = parentProvider.GetRequiredService<IScopedMemoryService>();
        var saved = (await parentService.SaveAsync(new Memory(MemoryType.Fact, "parent only knowledge"), "project")).Memory;

        var without = await _memoryStatusTool.SetStatusAsync("archived", saved.Id.ToString());
        Assert.Contains("ancestor", Assert.Single(without.Results).Error);

        var with = await _memoryStatusTool.SetStatusAsync("archived", saved.Id.ToString(), project: "parent");
        Assert.True(Assert.Single(with.Results).Changed);
        Assert.Equal(MemoryStatus.Archived, (await parentService.GetByIdAsync(saved.Id, "project"))!.Memory.Status);
    }

    [Fact]
    public async Task GlobalMemory_IsReachableWithoutAProjectScope()
    {
        var saved = await SaveAsync("deploys go through the blue pipeline", "global");
        var bare = Path.Combine(_root, "bare");
        Directory.CreateDirectory(bare);
        using var bareProvider = BuildProvider(bare);
        var tool = new MemoryStatusTool(bareProvider.GetRequiredService<IScopedMemoryService>());

        var response = await tool.SetStatusAsync("archived", saved.Id.ToString());

        Assert.True(Assert.Single(response.Results).Changed);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("1")]
    [InlineData("")]
    public async Task UnknownStatus_IsRejected(string status)
        => await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync(status, MemoryId.NewId().ToString()));

    [Fact]
    public async Task InvalidArguments_AreRejected()
    {
        var id = MemoryId.NewId().ToString();
        await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync("archived"));
        await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync("archived", id, [id]));
        await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync("archived", ids: Enumerable.Repeat(id, 51).ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync("archived", id, scope: "merged"));
        await Assert.ThrowsAsync<ArgumentException>(() => _memoryStatusTool.SetStatusAsync("archived", id, scope: "global", project: "parent"));
    }

    private sealed class NoopIntentionStorage : IIntentionStorage
    {
        public Task SaveAsync(Intention intention) => Task.CompletedTask;
        public Task<Intention?> GetByIdAsync(MemoryId id) => Task.FromResult<Intention?>(null);
        public Task<bool> DeleteAsync(MemoryId id) => Task.FromResult(true);
        public Task<IReadOnlyCollection<Intention>> ListAllAsync()
            => Task.FromResult<IReadOnlyCollection<Intention>>(Array.Empty<Intention>());
    }
}
