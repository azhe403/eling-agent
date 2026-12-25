using System.Text;
using CliWrap;
using CliWrap.Buffered;
using Eling.Core.Backup;
using Eling.Core.Git;

namespace Eling.Core.Tests;

[Collection(GitEnvironmentCollection.Name)]
public class GitBackupMirrorTests
{
    [Fact]
    public async Task Sync_ClonesTheRemote_CommitsAndPushes()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror-a"), remote, () => null);

        var empty = await mirror.SyncAsync("empty");
        Assert.True(empty.Success, empty.Error);

        await File.WriteAllTextAsync(Path.Combine(mirror.DirectoryPath, "apiker.json"), "{}");
        var first = await mirror.SyncAsync("backup: one");
        Assert.True(first.Success, first.Error);
        Assert.NotNull(first.HeadHash);

        var commit = Assert.Single(await mirror.LogAsync(10));
        Assert.Equal("backup: one", commit.Subject);

        var second = await mirror.SyncAsync("backup: nothing changed");
        Assert.True(second.Success, second.Error);
        Assert.Single(await mirror.LogAsync(10));

        var fresh = Path.Combine(workspace.Root, "fresh");
        await GitAsync(workspace.Root, "clone", remote, fresh);
        Assert.True(File.Exists(Path.Combine(fresh, "apiker.json")));
    }

    [Fact]
    public async Task TwoMirrors_RebaseOnEachOther()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);

        var mirrorA = new GitBackupMirror(Path.Combine(workspace.Root, "a"), remote, () => null);
        Assert.True((await mirrorA.SyncAsync("init a")).Success);
        await File.WriteAllTextAsync(Path.Combine(mirrorA.DirectoryPath, "a.txt"), "a");
        var pushedA = await mirrorA.SyncAsync("a");
        Assert.True(pushedA.Success, pushedA.Error);

        var mirrorB = new GitBackupMirror(Path.Combine(workspace.Root, "b"), remote, () => null);
        Assert.True((await mirrorB.SyncAsync("init b")).Success);
        await File.WriteAllTextAsync(Path.Combine(mirrorB.DirectoryPath, "b.txt"), "b");
        var pushedB = await mirrorB.SyncAsync("b");
        Assert.True(pushedB.Success, pushedB.Error);

        await File.WriteAllTextAsync(Path.Combine(mirrorA.DirectoryPath, "c.txt"), "c");
        var rebasedA = await mirrorA.SyncAsync("c");
        Assert.True(rebasedA.Success, rebasedA.Error);

        Assert.Equal(3, (await mirrorA.LogAsync(10)).Count);

        var fresh = Path.Combine(workspace.Root, "fresh");
        await GitAsync(workspace.Root, "clone", remote, fresh);
        Assert.True(File.Exists(Path.Combine(fresh, "a.txt")));
        Assert.True(File.Exists(Path.Combine(fresh, "b.txt")));
        Assert.True(File.Exists(Path.Combine(fresh, "c.txt")));
    }

    [Fact]
    public async Task Sync_InsideAGitHook_LeavesTheOuterRepositoryAlone()
    {
        // A git hook exports these for the repository being committed to, and
        // every process started from it inherits them.
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        var outer = Path.Combine(workspace.Root, "outer");
        await GitAsync(workspace.Root, "init", outer);
        var outerGit = Path.Combine(outer, ".git");
        var hookIndex = Path.Combine(outerGit, "next-index.lock");
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror"), remote, () => null);
        var hookEnvironment = new Dictionary<string, string>
        {
            ["GIT_DIR"] = outerGit,
            ["GIT_INDEX_FILE"] = hookIndex,
            ["GIT_AUTHOR_NAME"] = "Outer Author",
        };
        var previous = hookEnvironment.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);

        GitSyncResult result;
        IReadOnlyList<GitCommitInfo> log;
        try
        {
            foreach (var variable in hookEnvironment)
            {
                Environment.SetEnvironmentVariable(variable.Key, variable.Value);
            }

            Assert.True((await mirror.EnsureAsync()).Success);
            await File.WriteAllTextAsync(Path.Combine(mirror.DirectoryPath, "apiker.json"), "{}");
            result = await mirror.SyncAsync("backup: from a hook");
            log = await mirror.LogAsync(10);
        }
        finally
        {
            foreach (var variable in previous)
            {
                Environment.SetEnvironmentVariable(variable.Key, variable.Value);
            }
        }

        Assert.True(result.Success, result.Error);
        Assert.Equal("Eling Backup", Assert.Single(log).Author);
        Assert.False(File.Exists(hookIndex));
        Assert.DoesNotContain("Eling Backup", await File.ReadAllTextAsync(Path.Combine(outerGit, "config")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(outerGit, "refs", "heads")));
    }

    [Fact]
    public async Task Token_IsNeverWrittenToTheMirror()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        const string token = "super-secret-token-value";
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror"), remote, () => token);

        Assert.True((await mirror.SyncAsync("init")).Success);
        await File.WriteAllTextAsync(Path.Combine(mirror.DirectoryPath, "file.txt"), "x");
        var result = await mirror.SyncAsync("with token");
        Assert.True(result.Success, result.Error);

        foreach (var file in Directory.EnumerateFiles(mirror.DirectoryPath, "*", SearchOption.AllDirectories))
        {
            var text = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file));
            Assert.DoesNotContain(token, text);
        }
    }

    [Fact]
    public async Task Ensure_CreatesTheRepositoryWithoutACommit()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror"), remote, () => null);

        var result = await mirror.EnsureAsync();

        Assert.True(result.Success, result.Error);
        Assert.True(Directory.Exists(Path.Combine(mirror.DirectoryPath, ".git")));
        Assert.Empty(await mirror.LogAsync(10));
    }

    [Fact]
    public async Task Ensure_UnreachableRemote_FailsWithoutLeavingARepository()
    {
        using var workspace = new TempWorkspace();
        var mirror = new GitBackupMirror(
            Path.Combine(workspace.Root, "mirror"),
            Path.Combine(workspace.Root, "missing.git"),
            () => null);

        var result = await mirror.EnsureAsync();

        Assert.False(result.Success);
        Assert.Contains("clone", result.Error);
        Assert.False(mirror.IsRepository());
    }

    [Fact]
    public async Task Pull_ReplacesAnUnrelatedLocalHistoryWithTheRemote()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        var source = new GitBackupMirror(Path.Combine(workspace.Root, "source"), remote, () => null);
        Assert.True((await source.EnsureAsync()).Success);
        await File.WriteAllTextAsync(Path.Combine(source.DirectoryPath, "MANIFEST.json"), "real");
        Assert.True((await source.SyncAsync("real")).Success);

        // What a refused clone used to leave behind: a repository of its own.
        var stale = Path.Combine(workspace.Root, "stale");
        Directory.CreateDirectory(stale);
        var branch = (await Cli.Wrap("git").WithArguments(["symbolic-ref", "--short", "HEAD"])
            .WithEnvironmentVariables(environment => environment.ClearInheritedGitRepository())
            .WithWorkingDirectory(source.DirectoryPath).ExecuteBufferedAsync()).StandardOutput.Trim();
        await GitAsync(stale, "init", "-b", branch);
        await File.WriteAllTextAsync(Path.Combine(stale, "MANIFEST.json"), "stale");
        await GitAsync(stale, "add", "-A");
        await GitAsync(stale, "-c", "user.name=t", "-c", "user.email=t@localhost", "commit", "--no-gpg-sign", "-m", "stale");
        await File.WriteAllTextAsync(Path.Combine(stale, "leftover.txt"), "x");

        var mirror = new GitBackupMirror(stale, remote, () => null);
        var pulled = await mirror.PullAsync();

        Assert.True(pulled.Success, pulled.Error);
        Assert.Equal("real", await File.ReadAllTextAsync(Path.Combine(stale, "MANIFEST.json")));
        Assert.False(File.Exists(Path.Combine(stale, "leftover.txt")));
        Assert.Equal("real", Assert.Single(await mirror.LogAsync(10)).Subject);
    }

    [Fact]
    public async Task Pull_EmptyRemote_SaysThereIsNoBackup()
    {
        using var workspace = new TempWorkspace();
        var remote = await BareRemoteAsync(workspace);
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror"), remote, () => null);

        var result = await mirror.PullAsync();

        Assert.False(result.Success);
        Assert.Contains("no backup", result.Error);
    }

    private static async Task<string> BareRemoteAsync(TempWorkspace workspace)
    {
        var remote = Path.Combine(workspace.Root, "remote.git");
        await GitAsync(workspace.Root, "init", "--bare", remote);
        return remote;
    }

    private static async Task GitAsync(string workingDirectory, params string[] arguments)
    {
        var result = await Cli.Wrap("git")
            .WithArguments(arguments)
            .WithEnvironmentVariables(environment => environment.ClearInheritedGitRepository())
            .WithWorkingDirectory(workingDirectory)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();

        Assert.True(
            result.ExitCode == 0,
            $"git {string.Join(' ', arguments)} failed ({result.ExitCode}): {result.StandardError}");
    }
}
