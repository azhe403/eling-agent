using System.Diagnostics;
using System.Text;
using Eling.Core.Backup;

namespace Eling.Core.Tests;

public class GitBackupMirrorTests
{
    [Fact]
    public async Task Sync_ClonesTheRemote_CommitsAndPushes()
    {
        using var workspace = new TempWorkspace();
        var remote = BareRemote(workspace);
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
        Git(workspace.Root, "clone", remote, fresh);
        Assert.True(File.Exists(Path.Combine(fresh, "apiker.json")));
    }

    [Fact]
    public async Task TwoMirrors_RebaseOnEachOther()
    {
        using var workspace = new TempWorkspace();
        var remote = BareRemote(workspace);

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
        Git(workspace.Root, "clone", remote, fresh);
        Assert.True(File.Exists(Path.Combine(fresh, "a.txt")));
        Assert.True(File.Exists(Path.Combine(fresh, "b.txt")));
        Assert.True(File.Exists(Path.Combine(fresh, "c.txt")));
    }

    [Fact]
    public async Task Token_IsNeverWrittenToTheMirror()
    {
        using var workspace = new TempWorkspace();
        var remote = BareRemote(workspace);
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
        var remote = BareRemote(workspace);
        var mirror = new GitBackupMirror(Path.Combine(workspace.Root, "mirror"), remote, () => null);

        var result = await mirror.EnsureAsync();

        Assert.True(result.Success, result.Error);
        Assert.True(Directory.Exists(Path.Combine(mirror.DirectoryPath, ".git")));
        Assert.Empty(await mirror.LogAsync(10));
    }

    private static string BareRemote(TempWorkspace workspace)
    {
        var remote = Path.Combine(workspace.Root, "remote.git");
        Git(workspace.Root, "init", "--bare", remote);
        return remote;
    }

    private static void Git(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start git.");
        _ = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(
            process.ExitCode == 0,
            $"git {string.Join(' ', arguments)} failed ({process.ExitCode}): {stderr}");
    }
}
