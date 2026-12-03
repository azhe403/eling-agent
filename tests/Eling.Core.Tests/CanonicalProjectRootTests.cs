using Eling.Core.Scope;

namespace Eling.Core.Tests;

public sealed class CanonicalProjectRootTests
{
    [Fact]
    public void Resolve_LinkedWorktree_UsesGitCommonDirParentAsCanonical()
    {
        string[]? capturedArgs = null;
        Task<string?> Probe(string _, string[] args)
        {
            capturedArgs = args;
            return Task.FromResult<string?>("/repo/main/.git");
        }

        var result = CanonicalProjectRoot.Resolve("/repo/main/worktrees/feature", Probe);

        Assert.Equal(Path.GetFullPath("/repo/main"), result);
        Assert.NotNull(capturedArgs);
        Assert.Contains("--git-common-dir", capturedArgs!);
    }

    [Fact]
    public void Resolve_MainAndWorktree_WithSameCommonDir_ShareOneLocalShard()
    {
        Task<string?> Probe(string _, string[] __) => Task.FromResult<string?>("/repo/main/.git");

        var a = ElingPaths.ResolveProjectLocalDir(CanonicalProjectRoot.Resolve("/repo/main", Probe), "/xdg/data");
        var b = ElingPaths.ResolveProjectLocalDir(CanonicalProjectRoot.Resolve("/repo/main/worktrees/feature", Probe), "/xdg/data");

        Assert.Equal(a, b);
    }

    [Fact]
    public void Resolve_ProbeNull_FallsBackToStart()
    {
        var result = CanonicalProjectRoot.Resolve("/work/plain", (_, _) => Task.FromResult<string?>(null));

        Assert.Equal(Path.GetFullPath("/work/plain"), result);
    }

    [Fact]
    public void Resolve_ProbeThrows_FallsBackToStart()
    {
        Task<string?> Probe(string _, string[] __) => throw new InvalidOperationException("no git");

        var result = CanonicalProjectRoot.Resolve("/work/plain", Probe);

        Assert.Equal(Path.GetFullPath("/work/plain"), result);
    }

    [Fact]
    public void Resolve_RealGitRepo_MapsToToplevel()
    {
        var canonical = CanonicalProjectRoot.Resolve(AppContext.BaseDirectory);

        Assert.True(Directory.Exists(Path.Combine(canonical, ".git")));
    }
}
