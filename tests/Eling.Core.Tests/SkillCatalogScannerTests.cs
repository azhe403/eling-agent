using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Storage;
using Microsoft.Extensions.Logging;

using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillCatalogScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-skill-scanner-" + Guid.NewGuid().ToString("N"));

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(), "eling-skill-scanner-" + Guid.NewGuid().ToString("N") + ".db");

    private string SkillsDir => Path.Combine(_root, "skills");
    private string SkillFolder(string name) => Path.Combine(SkillsDir, name);
    private string SkillFile(string name) => Path.Combine(SkillFolder(name), "SKILL.md");

    private SqliteSkillIndex NewIndex() => new(_dbPath);

    private SkillCatalogScanner NewScanner(
        ISkillIndex? index = null,
        ILogger<SkillCatalogScanner>? logger = null,
        TimeProvider? time = null) =>
        new(index ?? NewIndex(), _root, logger, time);

    private SkillService NewService(ISkillIndex? index = null) =>
        new(new FileSystemSkillStorage(_root), index ?? NewIndex());

    [Fact]
    public async Task MissingSkillFile_WarnsOncePerWindow()
    {
        Directory.CreateDirectory(SkillFolder("broken"));
        var logger = new CapturingLogger();
        var scanner = NewScanner(logger: logger);

        await scanner.ScanAsync();
        await scanner.ScanAsync();

        Assert.Single(logger.Entries, e =>
            e.Level == LogLevel.Warning && e.Message.Contains("SKILL.md is missing", StringComparison.Ordinal));
        Assert.Single(logger.Entries, e =>
            e.Level == LogLevel.Debug && e.Message.Contains("SKILL.md is missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VanishedSkillRow_IsKeptUntilTheGraceThenRemoved()
    {
        await WriteElingSkill("gone");
        var index = NewIndex();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var scanner = NewScanner(index, time: clock);
        await scanner.ScanAsync();
        Assert.NotNull(await index.GetByNameAsync("gone"));

        Directory.Delete(SkillFolder("gone"), recursive: true);
        await scanner.ScanAsync();
        Assert.NotNull(await index.GetByNameAsync("gone"));

        clock.Advance(TimeSpan.FromSeconds(61));
        await scanner.ScanAsync();
        Assert.Null(await index.GetByNameAsync("gone"));
    }

    [Fact]
    public async Task VanishedSkillRow_ThatReappears_IsNotRemoved()
    {
        await WriteElingSkill("back");
        var index = NewIndex();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var scanner = NewScanner(index, time: clock);
        await scanner.ScanAsync();
        var saved = await File.ReadAllTextAsync(SkillFile("back"));

        Directory.Delete(SkillFolder("back"), recursive: true);
        await scanner.ScanAsync();
        Directory.CreateDirectory(SkillFolder("back"));
        await File.WriteAllTextAsync(SkillFile("back"), saved);
        await scanner.ScanAsync();

        Assert.NotNull(await index.GetByNameAsync("back"));
    }

    private sealed class CapturingLogger : ILogger<SkillCatalogScanner>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static SkillSaveInput NewInput(string name, string description = "does useful things", string body = "# body\n\nsteps") =>
        new(name, description, body);

    private static string ElingDoc(string id, string name, string description = "does useful things", string body = "# body\n\nsteps") =>
        $"---\nid: {id}\nname: {name}\ndescription: {description}\ncreatedAt: 2026-11-16T00:00:00.0000000+00:00\nupdatedAt: 2026-11-16T00:00:00.0000000+00:00\n---\n{body}\n";

    private async Task WriteElingSkill(string name)
    {
        var id = System.Ulid.NewUlid().ToString().ToLowerInvariant();
        Directory.CreateDirectory(SkillFolder(name));
        await File.WriteAllTextAsync(SkillFile(name), ElingDoc(id, name));
    }

    private static string ExternalDoc(string name, string description = "supplied by another tool") =>
        $"---\nname: {name}\ndescription: {description}\n---\n# {name}\n\nexternally supplied instructions\n";

    private byte[][] SnapshotCatalogBytes() =>
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(File.ReadAllBytes)
            .ToArray();

    [Fact]
    public async Task Scan_indexes_external_without_writing_files()
    {
        Directory.CreateDirectory(SkillFolder("external-helper"));
        await File.WriteAllTextAsync(SkillFile("external-helper"), ExternalDoc("external-helper"));
        await File.WriteAllTextAsync(Path.Combine(SkillFolder("external-helper"), "notes.txt"), "opaque payload\n");

        var before = SnapshotCatalogBytes();

        var index = NewIndex();
        var report = await NewScanner(index).ScanAsync();

        Assert.Equal(1, report.External);
        Assert.Equal(0, report.Discovered);
        Assert.Equal(0, report.Failed);

        var row = await index.GetByNameAsync("external-helper");
        Assert.NotNull(row);
        Assert.Equal(SkillOrigin.External, row!.Origin);

        var after = SnapshotCatalogBytes();
        Assert.Equal(before.Length, after.Length);
        for (var i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i], after[i]);
        }
    }

    [Fact]
    public async Task Scan_marks_missing_folders()
    {
        var index = NewIndex();
        var service = NewService(index);
        var saved = (await service.SaveAsync(NewInput("doomed-skill"))).Skill;

        Directory.Delete(SkillFolder("doomed-skill"), recursive: true);

        // Removal waits out a grace so a scan landing mid-rename does not
        // churn the row; after the grace, a truly missing folder is removed.
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var scanner = NewScanner(index, time: clock);
        var first = await scanner.ScanAsync();
        Assert.Equal(0, first.Missing);
        Assert.NotNull(await index.GetByNameAsync("doomed-skill"));

        clock.Advance(TimeSpan.FromSeconds(61));
        var report = await scanner.ScanAsync();

        Assert.Equal(1, report.Missing);
        Assert.Null(await index.GetByNameAsync("doomed-skill"));
        var (items, _, _) = await NewService(index).ListAsync(includeTrashed: false, origin: null);
        Assert.DoesNotContain(items, s => s.Name == "doomed-skill");
        Assert.NotEqual(default, saved.Id); // folder-based setup sanity check
    }

    [Fact]
    public async Task Scan_is_idempotent()
    {
        var index = NewIndex();
        await WriteElingSkill("eling-skill");
        Directory.CreateDirectory(SkillFolder("external-helper"));
        await File.WriteAllTextAsync(SkillFile("external-helper"), ExternalDoc("external-helper"));

        var first = await NewScanner(index).ScanAsync();
        Assert.Equal(1, first.Discovered);
        Assert.Equal(1, first.External);

        var second = await NewScanner(index).ScanAsync();
        Assert.Equal(0, second.Discovered);
        Assert.Equal(0, second.External);
        Assert.Equal(0, second.Missing);
        Assert.Equal(0, second.Failed);
        Assert.Equal(0, second.Renamed);
    }

    [Fact]
    public async Task Scan_collects_failure_reasons()
    {
        Directory.CreateDirectory(SkillFolder("broken-yaml"));
        await File.WriteAllTextAsync(
            SkillFile("broken-yaml"),
            "---\ndescription: \"unterminated\n---\nbody text\n");

        // Not a valid kebab-case folder name.
        Directory.CreateDirectory(SkillFolder("Bad_Name"));

        // Folder without SKILL.md.
        Directory.CreateDirectory(SkillFolder("no-file-skill"));

        var report = await NewScanner().ScanAsync();

        Assert.Equal(3, report.Failed);
        Assert.NotNull(report.Failures);
        Assert.Equal(3, report.Failures!.Count);
        Assert.Equal(report.Failed, report.Failures.Count);

        var byName = report.Failures.ToDictionary(f => f.Name!, StringComparer.Ordinal);
        Assert.Equal("frontmatter YAML invalid", byName["broken-yaml"].Reason);
        Assert.StartsWith("kebab-case violation", byName["Bad_Name"].Reason, StringComparison.Ordinal);
        Assert.Equal("SKILL.md is missing", byName["no-file-skill"].Reason);
        Assert.All(report.Failures, f => Assert.True(Path.IsPathRooted(f.Path)));
    }

    [Fact]
    public async Task Scan_collects_parse_error_message_for_eling_claims()
    {
        // A ULID 'id' with otherwise valid YAML makes the file Eling-looking but
        // unparseable (no description): the failure entry must carry the actual
        // parse error message, not the generic "YAML invalid" probe shortcut,
        // and never externalize the file.
        Directory.CreateDirectory(SkillFolder("claims-eling"));
        await File.WriteAllTextAsync(
            SkillFile("claims-eling"),
            $"---\nid: {System.Ulid.NewUlid().ToString().ToLowerInvariant()}\nname: claims-eling\n---\nbody\n");

        var report = await NewScanner().ScanAsync();

        Assert.Equal(1, report.Failed);
        var failure = Assert.Single(report.Failures!);
        Assert.Equal("claims-eling", failure.Name);
        Assert.False(string.IsNullOrWhiteSpace(failure.Reason));
        Assert.NotEqual("frontmatter YAML invalid", failure.Reason);
        Assert.StartsWith(Path.Combine(SkillsDir, "claims-eling"), failure.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Scan_skips_malformed_frontmatter()
    {
        Directory.CreateDirectory(SkillFolder("broken-skill"));
        await File.WriteAllTextAsync(
            SkillFile("broken-skill"),
            "---\ndescription: \"unterminated\n---\nbody text\n");

        var index = NewIndex();
        await WriteElingSkill("good-eling");
        Directory.CreateDirectory(SkillFolder("good-external"));
        await File.WriteAllTextAsync(SkillFile("good-external"), ExternalDoc("good-external"));

        var report = await NewScanner(index).ScanAsync();

        Assert.Equal(1, report.Failed);
        Assert.Equal(1, report.External);
        Assert.Equal(1, report.Discovered);
        Assert.NotNull(await index.GetByNameAsync("good-eling"));
        Assert.NotNull(await index.GetByNameAsync("good-external"));
    }

    [Fact]
    public async Task Scan_assigns_stable_ulid_to_external_across_rescans()
    {
        Directory.CreateDirectory(SkillFolder("external-helper"));
        await File.WriteAllTextAsync(SkillFile("external-helper"), ExternalDoc("external-helper"));

        var index = NewIndex();
        var first = await NewScanner(index).ScanAsync();
        var firstRow = await index.GetByNameAsync("external-helper");
        Assert.Equal(1, first.External);
        Assert.NotNull(firstRow);

        var second = await NewScanner(index).ScanAsync();
        var secondRow = await index.GetByNameAsync("external-helper");
        Assert.Equal(0, second.External);
        Assert.NotNull(secondRow);
        Assert.Equal(firstRow!.Id, secondRow!.Id);

        // The file is never written back: it still carries no Eling id.
        var content = await File.ReadAllTextAsync(SkillFile("external-helper"));
        Assert.DoesNotContain("id:", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scan_detects_folder_rename_by_ulid()
    {
        var index = NewIndex();
        var saved = (await NewService(index).SaveAsync(NewInput("old-name"))).Skill;

        // Simulate the index missing a rename: move the folder and rewrite the
        // name in frontmatter via storage (which does not touch the index).
        await new FileSystemSkillStorage(_root).RenameAsync("old-name", "new-name");

        var report = await NewScanner(index).ScanAsync();

        Assert.Equal(1, report.Renamed);
        Assert.Equal(0, report.Discovered);
        Assert.Equal(0, report.Missing);

        var renamed = await index.GetByNameAsync("new-name");
        Assert.NotNull(renamed);
        Assert.Equal(saved.Id, renamed!.Id);
        Assert.Null(await index.GetByNameAsync("old-name"));

        var (items, _, _) = await NewService(index).ListAsync(includeTrashed: false, origin: null);
        Assert.Single(items);
    }

    [Fact]
    public async Task Scan_trashed_eling_name_blocks_foreign_folder_adoption()
    {
        var index = NewIndex();
        var service = NewService(index);
        var saved = (await service.SaveAsync(NewInput("shared-name"))).Skill;
        await service.DeleteAsync("shared-name");

        // Foreign tooling drops a same-named folder into the active catalog.
        Directory.CreateDirectory(SkillFolder("shared-name"));
        await File.WriteAllTextAsync(SkillFile("shared-name"), ExternalDoc("shared-name"));

        var report = await NewScanner(index).ScanAsync();

        Assert.Equal(1, report.Failed);
        Assert.Equal(0, report.External);

        // The trashed Eling row is preserved — not re-keyed or replaced by an
        // external adoption.
        var row = await index.GetByNameAsync("shared-name");
        Assert.NotNull(row);
        Assert.Equal(SkillOrigin.Eling, row!.Origin);
        Assert.Equal(saved.Id, row.Id);
    }

    [Fact]
    public async Task Scan_keeps_trashed_rows_untouched()
    {
        var index = NewIndex();
        var service = NewService(index);
        await service.SaveAsync(NewInput("doomed-skill"));
        await service.DeleteAsync("doomed-skill");

        var report = await NewScanner(index).ScanAsync();

        Assert.Equal(0, report.Missing);
        var (items, total, _) = await service.ListAsync(includeTrashed: true, origin: null);
        Assert.Contains(items, s => s.Name == "doomed-skill");
        Assert.Equal(1, total);
    }

    public void Dispose()
    {
        TryDeleteDirectory(_root);
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(_dbPath + suffix))
                {
                    File.Delete(_dbPath + suffix);
                }
            }
            catch (Exception ex)
            {
                // best effort temp cleanup
                _ = ex.Message;
            }
        }
    }

    private sealed class FixedSources(params SkillSourceDescriptor[] sources) : ISkillSourceProvider
    {
        public IReadOnlyList<SkillSourceDescriptor> GetSources() => sources;
    }

    [Fact]
    public async Task Second_root_indexes_with_provenance_and_namespaced_names()
    {
        await WriteElingSkill("code-review");
        var agentRoot = Path.Combine(_root, "agent-skills");
        Directory.CreateDirectory(Path.Combine(agentRoot, "code-review"));
        await File.WriteAllTextAsync(Path.Combine(agentRoot, "code-review", "SKILL.md"), ExternalDoc("code-review"));
        Directory.CreateDirectory(Path.Combine(agentRoot, "unique-helper"));
        await File.WriteAllTextAsync(Path.Combine(agentRoot, "unique-helper", "SKILL.md"), ExternalDoc("unique-helper"));

        var index = NewIndex();
        var scanner = new SkillCatalogScanner(index, new FixedSources(new SkillSourceDescriptor("opencode", agentRoot)));
        await scanner.ScanAsync();

        Assert.NotNull(await index.GetByNameAsync("code-review"));          // catalog copy untouched
        // Names are namespaced against whatever the ambient catalog already
        // claims, so assert on the sourced row itself, not an exact name.
        var sourcedRows = (await index.ListAsync(includeTrashed: false, origin: null))
            .Where(s => s.Source?.Upstream == "opencode" && s.Name.StartsWith("code-review"))
            .ToList();
        var namespaced = Assert.Single(sourcedRows);
        Assert.Equal(SkillOrigin.External, namespaced.Origin);
        Assert.StartsWith("code-review-opencode", namespaced.Name);
        // The source doubles as a tag so the tag strip can filter by tool.
        Assert.Contains("opencode", namespaced.Tags);
        Assert.NotNull(await index.GetByNameAsync("unique-helper"));

        // A rescan must be idempotent: it reuses the namespaced name instead of
        // adding another suffix.
        await scanner.ScanAsync();
        var after = Assert.Single(
            (await index.ListAsync(includeTrashed: false, origin: null))
                .Where(s => s.Source?.Upstream == "opencode" && s.Name.StartsWith("code-review")));
        Assert.Equal(namespaced.Name, after.Name);
    }

    [Fact]
    public async Task Source_upstream_override_is_stored_on_the_row()
    {
        var agentRoot = Path.Combine(_root, "agent-skills");
        Directory.CreateDirectory(Path.Combine(agentRoot, "helper"));
        await File.WriteAllTextAsync(Path.Combine(agentRoot, "helper", "SKILL.md"), ExternalDoc("helper"));

        var index = NewIndex();
        var scanner = new SkillCatalogScanner(
            index, new FixedSources(new SkillSourceDescriptor("store-official", agentRoot, "store:official")));
        await scanner.ScanAsync();

        Assert.Equal("store:official", (await index.GetByNameAsync("helper"))!.Source!.Upstream);
    }

    [Fact]
    public async Task Two_roots_with_the_same_folder_name_stay_distinct_across_rescans()
    {
        var rootA = Path.Combine(_root, "agent-a");
        var rootB = Path.Combine(_root, "agent-b");
        foreach (var root in new[] { rootA, rootB })
        {
            Directory.CreateDirectory(Path.Combine(root, "collide"));
            await File.WriteAllTextAsync(Path.Combine(root, "collide", "SKILL.md"), ExternalDoc("collide"));
        }

        var index = NewIndex();
        var scanner = new SkillCatalogScanner(
            index,
            new FixedSources(
                new SkillSourceDescriptor("opencode", rootA),
                new SkillSourceDescriptor("claude", rootB)));
        await scanner.ScanAsync();
        await scanner.ScanAsync();

        Assert.NotNull(await index.GetByNameAsync("collide"));
        Assert.NotNull(await index.GetByNameAsync("collide-claude"));
    }

    [Fact]
    public async Task Absent_source_root_does_not_remove_indexed_rows()
    {
        var agentRoot = Path.Combine(_root, "agent-skills");
        Directory.CreateDirectory(Path.Combine(agentRoot, "helper"));
        await File.WriteAllTextAsync(Path.Combine(agentRoot, "helper", "SKILL.md"), ExternalDoc("helper"));

        var index = NewIndex();
        var scanner = new SkillCatalogScanner(index, new FixedSources(new SkillSourceDescriptor("opencode", agentRoot)));
        await scanner.ScanAsync();
        Assert.NotNull(await index.GetByNameAsync("helper"));

        Directory.Delete(agentRoot, recursive: true);
        await scanner.ScanAsync();
        Assert.NotNull(await index.GetByNameAsync("helper"));               // not treated as missing
    }

    [Fact]
    public async Task Unknown_source_without_a_root_is_skipped_not_removed()
    {
        var index = NewIndex();
        await index.AdoptExternalScanResultAsync(
            new Skill.Skill("orphan", "d", "b", source: new SkillSource("gone", true)),
            "skills/orphan/SKILL.md",
            sourceRoot: null);

        await NewScanner(index).ScanAsync();

        Assert.NotNull(await index.GetByNameAsync("orphan"));
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            // best effort temp cleanup
            _ = ex.Message;
        }
    }
}
