using Eling.Backend.Mcp;
using Eling.Backend.Mcp.Tools;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;
using Eling.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>
/// A save into an ancestor <c>.eling</c> works from a child folder that has no
/// <c>.eling</c> of its own, and the write never creates one in that child.
/// </summary>
public sealed class ParentScopeWriteWithoutOwnScopeTests : IDisposable
{
    private readonly string _root;

    public ParentScopeWriteWithoutOwnScopeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-parent-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception ex) { TestLogs.Log("test cleanup: delete parent scope root failed", ex); }
    }

    [Fact]
    public async Task MemorySave_ToParent_FromChildWithoutOwnScope_WritesParent_AndCreatesNoChildScope()
    {
        var parent = Path.Combine(_root, "parent");
        Directory.CreateDirectory(Path.Combine(parent, ".eling"));
        var child = Path.Combine(parent, "integrations", "payments");
        Directory.CreateDirectory(child);

        var services = new ServiceCollection();
        var userRoot = Path.Combine(_root, "user-scope");
        Directory.CreateDirectory(userRoot);
        services.AddElingCoreServices(ScopeChain.Discover(child), new UserScope(userRoot));
        await using var provider = services.BuildServiceProvider();
        var scoped = provider.GetRequiredService<IScopedMemoryService>();
        Assert.False(scoped.HasOwnScope);

        var write = new MemoryWriteTool(
            provider.GetRequiredService<IMemoryService>(),
            scoped,
            notifier: new NullMemoryChangeNotifier());

        var saved = await write.SaveAsync("parent-only fact", scope: "project", project: "parent");

        Assert.Equal("created", saved.Action);
        Assert.True(File.Exists(Path.Combine(parent, ".eling", "memories", saved.Id.ToString() + ".md")));
        Assert.False(Directory.Exists(Path.Combine(child, ".eling")));
    }

    [Fact]
    public async Task ExplicitProjectSave_WithParent_ReturnsInitRequired_NamingParent_AndSavesNothing()
    {
        var parent = Path.Combine(_root, "parent");
        Directory.CreateDirectory(Path.Combine(parent, ".eling"));
        var child = Path.Combine(parent, "integrations", "payments");
        Directory.CreateDirectory(child);

        var (write, _) = await BuildAsync(child);
        var response = await write.SaveAsync("needs a parent", scope: "project");

        Assert.Equal("init-required", response.Action);
        Assert.True(response.InitRequired);
        Assert.Contains("Parent scope(s) available: parent", response.Message);
        Assert.Contains("project=<name>", response.Message);
        Assert.DoesNotContain("Ask the user for approval, then call memory_init_project", response.Message);
        Assert.Equal(0, CountMemoryFiles(parent));
        Assert.False(Directory.Exists(Path.Combine(child, ".eling")));
    }

    [Fact]
    public async Task ExplicitProjectSave_WithoutAnyParent_KeepsInitRequiredMessage()
    {
        var fresh = Path.Combine(_root, "fresh");
        Directory.CreateDirectory(fresh);

        var (_, scoped) = await BuildAsync(fresh);
        var ex = await Assert.ThrowsAsync<ProjectScopeNotInitializedException>(
            () => scoped.SaveAsync(new Memory(MemoryType.Fact, "no parent anywhere"), "project"));

        Assert.Empty(ex.ParentNames);
        Assert.Equal(
            ProjectScopeNotInitializedException.MessageFor(ex.Cwd, null),
            $"No project scope initialized at '{ex.Cwd}'. Ask the user for approval, then call memory_init_project.");
        Assert.False(Directory.Exists(Path.Combine(fresh, ".eling")));
    }

    private async Task<(MemoryWriteTool Write, IScopedMemoryService Scoped)> BuildAsync(string cwd)
    {
        var services = new ServiceCollection();
        var userRoot = Path.Combine(_root, "user-scope-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(userRoot);
        services.AddElingCoreServices(ScopeChain.Discover(cwd), new UserScope(userRoot));
        var provider = services.BuildServiceProvider();
        var scoped = provider.GetRequiredService<IScopedMemoryService>();
        var write = new MemoryWriteTool(
            provider.GetRequiredService<IMemoryService>(),
            scoped,
            notifier: new NullMemoryChangeNotifier());
        return (write, scoped);
    }

    private static int CountMemoryFiles(string scopeRoot)
    {
        var dir = Path.Combine(scopeRoot, ".eling", "memories");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.md").Length : 0;
    }
}
