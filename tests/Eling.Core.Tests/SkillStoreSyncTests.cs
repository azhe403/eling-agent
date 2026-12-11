using System.Diagnostics;
using Eling.Core.Skill.Store;

using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillStoreSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-store-sync-" + Guid.NewGuid().ToString("N"));

    private string ConfigPath => Path.Combine(_root, "skill-store.json");

    private SkillStoreConfigStore NewConfig() => new(ConfigPath);

    private string CreateRepoWithSkill(string skillName)
    {
        var repo = Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(repo, "skills", skillName));
        File.WriteAllText(
            Path.Combine(repo, "skills", skillName, "SKILL.md"),
            $"---\nname: {skillName}\ndescription: from the store\n---\n# {skillName}\n");
        RunGit(repo, "init", "-q");
        RunGit(repo, "add", ".");
        RunGit(repo, "-c", "user.email=test@example.com", "-c", "user.name=Test", "commit", "-q", "-m", "init");
        return repo;
    }

    private static void RunGit(string workdir, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workdir,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
    }

    [Fact]
    public async Task Sync_clones_a_configured_repo_into_the_cache()
    {
        var repo = CreateRepoWithSkill("demo");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("official", repo));

        var report = await new SkillStoreService(config).SyncAsync();

        Assert.Equal(1, report.Refreshed);
        Assert.Equal(0, report.Failed);
        Assert.True(File.Exists(Path.Combine(config.ResolveCachePath("official"), "skills", "demo", "SKILL.md")));
    }

    [Fact]
    public async Task Failed_fetch_keeps_the_previous_snapshot()
    {
        var repo = CreateRepoWithSkill("demo");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("official", repo));
        var service = new SkillStoreService(config);
        Assert.Equal(1, (await service.SyncAsync()).Refreshed);

        DeleteDirectory(repo);
        var report = await service.SyncAsync();

        Assert.Equal(1, report.Failed);
        Assert.Single(report.Errors);
        Assert.True(Directory.Exists(config.ResolveCachePath("official")));
    }

    [Fact]
    public async Task A_later_commit_is_pulled_into_the_existing_clone()
    {
        var repo = CreateRepoWithSkill("demo");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("official", repo));
        var service = new SkillStoreService(config);
        await service.SyncAsync();

        Directory.CreateDirectory(Path.Combine(repo, "skills", "later"));
        await File.WriteAllTextAsync(
            Path.Combine(repo, "skills", "later", "SKILL.md"),
            "---\nname: later\ndescription: d\n---\n# later\n");
        RunGit(repo, "add", ".");
        RunGit(repo, "-c", "user.email=test@example.com", "-c", "user.name=Test", "commit", "-q", "-m", "later");

        await service.SyncAsync();

        Assert.True(File.Exists(Path.Combine(config.ResolveCachePath("official"), "skills", "later", "SKILL.md")));
    }

    /// <summary>
    /// Git objects are read-only on Windows; clear the attribute or the
    /// recursive delete fails with UnauthorizedAccessException.
    /// </summary>
    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }

    public void Dispose()
    {
        try
        {
            DeleteDirectory(_root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = ex.Message;
        }
    }
}
