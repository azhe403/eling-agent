using CliWrap;
using CliWrap.Buffered;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Storage;
using Eling.Core.Skill.Store;

using Xunit;

namespace Eling.Core.Tests;

[Collection(GitEnvironmentCollection.Name)]
public sealed class SkillStoreSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-store-sync-" + Guid.NewGuid().ToString("N"));

    private string ConfigPath => Path.Combine(_root, "skill-store.json");

    private SkillStoreConfigStore NewConfig() => new(ConfigPath);

    private sealed class FixedSources(params SkillSourceDescriptor[] sources) : ISkillSourceProvider
    {
        public IReadOnlyList<SkillSourceDescriptor> GetSources() => sources;
    }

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
        // Pin every repository-selecting variable: the test must set up its
        // own repo even when an enclosing hook exported GIT_DIR or GIT_INDEX_FILE
        // (a partial commit exports its temporary index to the pre-commit hook,
        // and this suite runs inside that hook).
        BufferedCommandResult result = Cli.Wrap("git")
            .WithEnvironmentVariables(b => b
                .Set("GIT_DIR", ".git")
                .Set("GIT_WORK_TREE", ".")
                .Set("GIT_INDEX_FILE", null))
            .WithArguments(arguments)
            .WithWorkingDirectory(workdir)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync()
            .GetAwaiter()
            .GetResult();
        Assert.True(result.ExitCode == 0, result.StandardError);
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
    public async Task Installed_copy_records_a_marker_and_can_be_updated()
    {
        var repo = CreateRepoWithSkill("demo");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("official", repo));
        var store = new SkillStoreService(config);
        await store.SyncAsync();

        var index = new SqliteSkillIndex(Path.Combine(_root, "skill-index.db"));
        var scanner = new SkillCatalogScanner(index, new FixedSources(
            new SkillSourceDescriptor("store-official", config.ResolveCachePath("official"), "store:official", Recursive: true)));
        await scanner.ScanAsync();

        var catalogRoot = Path.Combine(_root, "catalog");
        var catalogSkills = Path.Combine(catalogRoot, SkillCatalogPaths.SkillsSubdir);
        var service = new SkillService(new FileSystemSkillStorage(catalogRoot), index, skillStore: store);
        await service.InstallFromStoreAsync("demo");

        var marker = SkillStoreMarkerFile.Read(Path.Combine(catalogSkills, "demo"));
        Assert.NotNull(marker);
        Assert.Equal("official", marker!.RepoKey);
        Assert.False(Assert.Single(await store.ListInstalledAsync(catalogSkills)).UpdateAvailable);

        // A second install of the same copy points at the store management,
        // not at a misleading "not from the store" validation error.
        var retry = await Assert.ThrowsAsync<SkillConflictException>(
            () => service.InstallFromStoreAsync("demo"));
        Assert.Contains("Updates view", retry.Message);

        // A new commit in the repository makes an update available, and
        // updating replaces the catalog copy.
        await File.WriteAllTextAsync(
            Path.Combine(repo, "skills", "demo", "SKILL.md"),
            "---\nname: demo\ndescription: updated from the store\n---\n# demo updated\n");
        RunGit(repo, "add", ".");
        RunGit(repo, "-c", "user.email=test@example.com", "-c", "user.name=Test", "commit", "-q", "-m", "update");
        await store.SyncAsync();

        Assert.True(Assert.Single(await store.ListInstalledAsync(catalogSkills)).UpdateAvailable);
        await service.UpdateFromStoreAsync("demo");

        var document = await File.ReadAllTextAsync(Path.Combine(catalogSkills, "demo", "SKILL.md"));
        Assert.Contains("demo updated", document);
        Assert.False(Assert.Single(await store.ListInstalledAsync(catalogSkills)).UpdateAvailable);
    }

    [Fact]
    public async Task Probe_counts_a_repo_skills_and_rejects_an_unreachable_one()
    {
        var repo = CreateRepoWithSkill("demo");
        var service = new SkillStoreService(NewConfig());

        Assert.Equal(1, await service.ProbeAsync(new SkillStoreRepository("probe", repo)));

        await Assert.ThrowsAsync<SkillStoreFetchException>(() =>
            service.ProbeAsync(new SkillStoreRepository("missing", Path.Combine(_root, "does-not-exist"))));
    }

    [Fact]
    public async Task Auto_sync_fetches_only_repositories_that_opted_in()
    {
        var autoRepo = CreateRepoWithSkill("auto-skill");
        var manualRepo = CreateRepoWithSkill("manual-skill");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("auto", autoRepo, AutoSync: true));
        await config.AddAsync(new SkillStoreRepository("manual", manualRepo));
        var service = new SkillStoreService(config);

        var report = await service.SyncAutoAsync();

        Assert.Equal(1, report.Refreshed);
        Assert.True(Directory.Exists(config.ResolveCachePath("auto")));
        Assert.False(Directory.Exists(config.ResolveCachePath("manual")));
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

    [Fact]
    public async Task Sync_does_not_write_to_an_inherited_index_file()
    {
        // A partial commit exports its temporary index as GIT_INDEX_FILE to
        // the pre-commit hook. The store's git commands must answer for their
        // own cache repository, never write into that outer index.
        var repo = CreateRepoWithSkill("demo");
        var config = NewConfig();
        await config.AddAsync(new SkillStoreRepository("official", repo));
        var service = new SkillStoreService(config);
        await service.SyncAsync();

        var inheritedIndex = Path.Combine(_root, "inherited.index");
        var previous = Environment.GetEnvironmentVariable("GIT_INDEX_FILE");
        try
        {
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", inheritedIndex);
            await service.SyncAsync(); // fetch + reset --hard on the existing clone
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", previous);
        }

        Assert.False(File.Exists(inheritedIndex));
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
