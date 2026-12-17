using CliWrap;
using CliWrap.Buffered;
using Eling.Backend.Mcp.Tools;

namespace Eling.Backend.Tests;

[Collection(GitEnvironmentCollection.Name)]
public sealed class GitStatusReaderTests : IDisposable
{
    private readonly string _root;
    private readonly string? _previousGitDir;
    private readonly string? _previousGitIndexFile;

    public GitStatusReaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-git-status-reader-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        _previousGitDir = Environment.GetEnvironmentVariable("GIT_DIR");
        _previousGitIndexFile = Environment.GetEnvironmentVariable("GIT_INDEX_FILE");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("GIT_DIR", _previousGitDir);
        Environment.SetEnvironmentVariable("GIT_INDEX_FILE", _previousGitIndexFile);
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void PorcelainParser_CleanOutput_HasNoEntries()
    {
        var state = GitStatusReader.ParsePorcelain("");

        Assert.False(state.HasStagedChanges);
        Assert.Empty(state.StagedPaths);
    }

    [Fact]
    public void PorcelainParser_StagedModification_IsDetected()
    {
        var state = GitStatusReader.ParsePorcelain("M  src/a.cs\n");

        Assert.True(state.HasStagedChanges);
        Assert.Equal(new[] { "src/a.cs" }, state.StagedPaths);
    }

    [Fact]
    public void PorcelainParser_UnstagedAndUntracked_AreNotStaged()
    {
        var state = GitStatusReader.ParsePorcelain(" M src/a.cs\n?? src/new.cs\n");

        Assert.False(state.HasStagedChanges);
        Assert.Empty(state.StagedPaths);
    }

    [Fact]
    public void PorcelainParser_RenamedEntry_UsesNewPath()
    {
        var state = GitStatusReader.ParsePorcelain("R  old/name.cs -> new/name.cs\n");

        Assert.True(state.HasStagedChanges);
        Assert.Equal(new[] { "new/name.cs" }, state.StagedPaths);
    }

    [Fact]
    public void PorcelainParser_QuotedPath_IsUnquoted()
    {
        var state = GitStatusReader.ParsePorcelain("A  \"src/quo ted.cs\"\n");

        Assert.True(state.HasStagedChanges);
        Assert.Equal(new[] { "src/quo ted.cs" }, state.StagedPaths);
    }

    [Fact]
    public void PorcelainParser_CrLfAndBlankLines_AreTolerated()
    {
        var state = GitStatusReader.ParsePorcelain("M  src/a.cs\r\n\r\nA  src/b.cs\r\n");

        Assert.True(state.HasStagedChanges);
        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, state.StagedPaths);
    }

    [Fact]
    public async Task TryRead_IgnoresInheritedGitEnvironment_FromCaller()
    {
        // A caller can carry GIT_DIR / GIT_INDEX_FILE from an enclosing git
        // hook or shared checkout. The reader must answer for the checkout it
        // was given, never for the one the environment points at.
        var noisy = await InitRepo("noisy");
        await File.WriteAllTextAsync(Path.Combine(noisy, "noisy.txt"), "staged");
        await RunGit(noisy, "add", "noisy.txt");
        var clean = await InitRepo("clean");

        Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(noisy, ".git"));
        Environment.SetEnvironmentVariable("GIT_INDEX_FILE", Path.Combine(noisy, ".git", "index"));

        var state = await GitStatusReader.TryRead(clean, logger: null, CancellationToken.None);

        Assert.NotNull(state);
        Assert.False(state!.HasStagedChanges);
        Assert.Empty(state.StagedPaths);
        Assert.Equal("clean", state.CurrentBranch);
    }

    private async Task<string> InitRepo(string branch)
    {
        var dir = Path.Combine(_root, branch);
        Directory.CreateDirectory(dir);
        await RunGit(dir, "init", "-b", branch);
        return dir;
    }

    private static async Task RunGit(string workingDirectory, params string[] args)
    {
        // Pin every repository-selecting variable: the test must set up its
        // own repo even when an enclosing hook exported GIT_DIR or GIT_INDEX_FILE.
        var result = await Cli.Wrap("git")
            .WithEnvironmentVariables(b => b
                .Set("GIT_DIR", ".git")
                .Set("GIT_WORK_TREE", ".")
                .Set("GIT_INDEX_FILE", null))
            .WithArguments(args)
            .WithWorkingDirectory(workingDirectory)
            .ExecuteBufferedAsync();
        Assert.True(result.ExitCode == 0, $"git {string.Join(' ', args)} exited with {result.ExitCode}: {result.StandardError}");
    }
}
