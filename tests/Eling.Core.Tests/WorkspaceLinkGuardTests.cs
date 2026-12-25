using Eling.Core.Codebase;
using Eling.Core.Exceptions;
using Eling.Core.FileSystem;

namespace Eling.Core.Tests;

/// <summary>Needs the right to create symbolic links; on Windows that is Developer Mode.</summary>
public sealed class WorkspaceLinkGuardTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("eling-links-").FullName;
    private readonly string _root;
    private readonly string _outside;

    public WorkspaceLinkGuardTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_temp, "ws")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_temp, "outside")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "real", "deep"));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("missing/../../outside/not-there-yet")]
    [InlineData("real/deep/../../../outside")]
    public void LinksThatLeadOut_AreRefused(string target)
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "link"), target);
        var guard = new WorkspaceLinkGuard(_root);

        Assert.Throws<PathSandboxException>(() => guard.Resolve("link"));
        Assert.Throws<PathSandboxException>(() => guard.Resolve("link/new/file.txt"));
        Assert.False(guard.Allows("link/new/file.txt"));
    }

    [Fact]
    public void ChainsAndDotDotBehindALink_FollowTheRealFolders()
    {
        // "hop/../x" leaves the folder that hop leads to, not the folder that holds hop.
        Directory.CreateSymbolicLink(Path.Combine(_root, "real", "deep", "hop"), _root);
        File.CreateSymbolicLink(Path.Combine(_root, "sneaky"), "real/deep/hop/../outside/a.txt");
        Directory.CreateSymbolicLink(Path.Combine(_root, "first"), "second");
        Directory.CreateSymbolicLink(Path.Combine(_root, "second"), _outside);
        var guard = new WorkspaceLinkGuard(_root);

        Assert.Throws<PathSandboxException>(() => guard.Resolve("sneaky"));
        Assert.Throws<PathSandboxException>(() => guard.Resolve("first/a.txt"));
    }

    [Fact]
    public void LinksInside_ALinkedRoot_AndMissingPaths_Work()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "inner"), Path.Combine(_root, "real"));
        var alias = Path.Combine(_temp, "alias");
        Directory.CreateSymbolicLink(alias, _root);

        var guard = new WorkspaceLinkGuard(alias);

        Assert.EndsWith(Path.Combine("ws", "real", "deep", "new.txt"), guard.Resolve("inner/deep/new.txt"));
        Assert.True(guard.Allows(alias));
        Assert.True(guard.Allows(Path.Combine(alias, "a", "b", "c")));
        Assert.False(guard.Allows(_outside));
    }

    [Fact]
    public void ALoop_IsAnError_NotAnEndlessSearch()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "a"), "b");
        Directory.CreateSymbolicLink(Path.Combine(_root, "b"), "a");
        var guard = new WorkspaceLinkGuard(_root);

        Assert.ThrowsAny<IOException>(() => guard.Resolve("a/x"));
        Assert.False(guard.Allows("a/x"));
    }

    [Fact]
    public async Task ConfinedIndexing_LeavesOutAndPurgesWhatLeadsOut_AndTheDefaultIsUnchanged()
    {
        File.WriteAllText(Path.Combine(_outside, "secret.md"), "outsidesecret");
        File.WriteAllText(Path.Combine(_root, "real", "own.md"), "insidetext");
        Directory.CreateSymbolicLink(Path.Combine(_root, "docs"), _outside);
        File.CreateSymbolicLink(Path.Combine(_root, "one.md"), Path.Combine(_outside, "secret.md"));
        File.CreateSymbolicLink(Path.Combine(_root, "two.md"), Path.Combine(_root, "real", "own.md"));
        using var index = new SqliteCodebaseIndex(Path.Combine(_temp, "index.db"));
        var service = new CodebaseIndexService(_root, index);

        await service.IndexAsync();
        Assert.Equal(["docs/secret.md", "one.md", "real/own.md", "two.md"], (await index.ListPathsAsync()).Order());

        await service.IndexAsync(confineLinks: true);
        Assert.Equal(["real/own.md", "two.md"], (await index.ListPathsAsync()).Order());

        await service.IndexAsync(full: true, pathPrefixes: ["docs", "one.md"], confineLinks: true);
        Assert.Empty(await service.SearchAsync("outsidesecret"));
        Assert.NotEmpty(await service.SearchAsync("insidetext"));
    }

    [Fact]
    public async Task ConfinedIndexing_DoesNotWalkAFolderLinkedIntoItself()
    {
        File.WriteAllText(Path.Combine(_root, "real", "own.md"), "insidetext");
        Directory.CreateSymbolicLink(Path.Combine(_root, "real", "again"), _root);
        using var index = new SqliteCodebaseIndex(Path.Combine(_temp, "index.db"));

        await new CodebaseIndexService(_root, index).IndexAsync(confineLinks: true);

        Assert.Equal(["real/own.md"], await index.ListPathsAsync());
    }

    [Fact]
    public void FolderComparison_IgnoresCaseOnlyWhereTheFileSystemDoes()
    {
        var ignoresCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        var other = Path.Combine(_temp, "WS");

        Assert.Equal(ignoresCase, WorkspacePath.AreSame(_root, other));
        Assert.Equal(ignoresCase, WorkspacePath.IsInside(Path.Combine(other, "a"), _root));
        Assert.True(WorkspacePath.AreSame(_root, _root + Path.DirectorySeparatorChar));
        Assert.False(WorkspacePath.IsInside(_root + "-other", _root));
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);
}
