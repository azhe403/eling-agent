using Eling.Backend.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerTreeStateStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-apikertree-{Guid.NewGuid():N}");

    private ApikerTreeStateStore NewStore()
    {
        Directory.CreateDirectory(_root);
        return new ApikerTreeStateStore(new UserScope(_root), NullLogger<ApikerTreeStateStore>.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void MissingFile_ReadsDefaultPosition()
    {
        var state = NewStore().Read();

        Assert.Empty(state.CollapsedModules);
        Assert.Empty(state.OpenFolders);
        Assert.Empty(state.OpenScratchFolders);
        Assert.False(state.ScratchCollapsed);
    }

    [Fact]
    public void OneChange_KeepsTheOtherNodes()
    {
        var store = NewStore();
        store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.CollapsedModules, Key = "m1", Open = false });
        store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.OpenFolders, Key = "f1", Open = true });

        var next = store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.OpenFolders, Key = "f2", Open = true });

        Assert.Equal(new[] { "m1" }, next.CollapsedModules);
        Assert.Equal(new[] { "f1", "f2" }, next.OpenFolders);
        Assert.Equal(new[] { "m1" }, NewStore().Read().CollapsedModules);
    }

    [Fact]
    public void ReopeningNode_RemovesItFromCollapsed()
    {
        var store = NewStore();
        store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.CollapsedModules, Key = "m1", Open = false });

        var next = store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.CollapsedModules, Key = "m1", Open = true });

        Assert.Empty(next.CollapsedModules);
    }

    [Fact]
    public void ScratchCollapsed_IgnoresKeyAndInvertsOpen()
    {
        var store = NewStore();

        var closed = store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.ScratchCollapsed, Open = false });
        var opened = store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.ScratchCollapsed, Key = "ignored", Open = true });

        Assert.True(closed.ScratchCollapsed);
        Assert.False(opened.ScratchCollapsed);
    }

    [Fact]
    public void UnknownSection_FailsValidation()
    {
        var error = ApikerTreeStateStore.Validate(new ApikerTreeStateChange { Section = "nope", Key = "x", Open = true });

        Assert.NotNull(error);
    }

    [Fact]
    public void KeyedSection_WithoutKey_FailsValidation()
    {
        var error = ApikerTreeStateStore.Validate(new ApikerTreeStateChange { Section = ApikerTreeStateStore.OpenFolders, Key = " ", Open = true });

        Assert.NotNull(error);
    }

    [Fact]
    public void Change_MovesTreeStateToken_ButNotApikerToken()
    {
        var store = NewStore();
        var apiker = new JsonApikerStore(new UserScope(_root), NullLogger<JsonApikerStore>.Instance);
        var treeBefore = store.ChangeToken();
        var apikerBefore = apiker.ChangeToken();

        store.Change(new ApikerTreeStateChange { Section = ApikerTreeStateStore.OpenScratchFolders, Key = "a/b", Open = true });

        Assert.NotEqual(treeBefore, store.ChangeToken());
        Assert.Equal(apikerBefore, apiker.ChangeToken());
    }
}
