# Agentic Skill Sources & Skill Store Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make every local agentic skill folder (OpenCode, Claude Code, …) visible to Eling as read-only external skills with provenance, and add a skill store that searches configured remote repositories and installs skills into the catalog as external.

**Architecture:** One SQLite skill index gains provenance columns (`source_upstream`, `source_tracked`, `source_root`) and a source-aware path resolver. `SkillCatalogScanner` walks the catalog plus every discovered source root (and store cache), namespacing collisions instead of dropping skills. The store is a configured repository list fetched explicitly by `skill_store_sync`; `skill_install` copies a store skill into `~/.agents/skills` as an external skill carrying `source: { upstream: "store:<repoKey>" }`.

**Tech Stack:** .NET 10 (C#), ASP.NET Core, xUnit, SQLite (Microsoft.Data.Sqlite), Next.js dashboard (React/TypeScript, Vitest), git CLI.

**Spec:** `docs/superpowers/specs/2026-11-24-opencode-external-skills-design.md`

## Global Constraints

- Target `net10.0`, nullable enabled. One public type per file; no tuples in `Eling.Backend` (CodeOrganizationConventionTests); no silent catch outside the allowlist.
- `~/.agents/skills` is the only managed catalog. Any skill read from outside it is `external`, regardless of name.
- Source roots are read-only: never `Directory.CreateDirectory`, write, rename, or delete inside `~/.config/opencode/skills`, `~/.claude/skills`, store caches, or any discovered root.
- Every new `[McpServerTool]` must be registered in `src/backend/Eling.Backend/Tools/ToolCatalog.cs` under the skills group; `ToolCatalogTests` enforce it.
- Before any `git add`/`git commit`: take the commit lease with `commit_lease(caller_id, ttl_seconds: 1800)` and release it with `commit_release` afterwards (success or failure). Never bypass hooks.
- Commit messages are one short conventional line, e.g. `feat(skills): index local agentic skill sources`.
- Backend tests: `dotnet test <project> --filter "FullyQualifiedName~<Class>"`. Full suite: `dotnet test Eling.slnx`.
- Frontend tests: `pnpm --filter eling-dashboard exec vitest run <file>`. While the 4427 dev server runs, type-check with `pnpm --filter eling-dashboard exec tsc --noEmit`, never `pnpm build`.
- Keep the existing single-root scanner/storage/watcher constructors working; add overloads rather than breaking current tests.

## Review Focus

1. A source root disappears mid-session (tool uninstalled, drive unmounted) → its indexed rows must survive, not be deleted as "missing".
2. The same skill name exists in two roots → both stay visible via the `-<sourceKey>` suffix; nothing is silently shadowed.
3. A configured repository is unreachable, private, or moved → sync reports failure, keeps the previous snapshot, and search keeps working.
4. Installing a store skill whose name already exists in the catalog → refused with a conflict, never overwritten.
5. Broken or hostile store content (paths escaping the skill folder, unreadable SKILL.md, huge folder) → refused or skipped, never copied outside the folder or executed.

---

## File Structure

Backend (C#):

- `src/backend/Eling.Core/Scope/SkillSourceDescriptor.cs` (new) — record for a discovered source.
- `src/backend/Eling.Core/Scope/SkillSourceDiscovery.cs` (new) — structural discovery under the user home.
- `src/backend/Eling.Core/Skill/ISkillSourceProvider.cs` + `CompositeSkillSourceProvider.cs` (new) — dynamic source list for the scanner.
- `src/backend/Eling.Core/Skill/SkillPathResolver.cs` (new) — the single `body_path` → absolute path resolver.
- `src/backend/Eling.Core/Skill/Store/SkillStoreRepository.cs`, `SkillStoreConfigStore.cs`, `ISkillStoreService.cs`, `SkillStoreService.cs`, `SkillStoreSyncReport.cs` (new) — store config + fetch.
- `src/backend/Eling.Core/Skill/Storage/ISkillIndex.cs`, `SqliteSkillIndex.cs` (edit) — provenance columns, migration, row paths.
- `src/backend/Eling.Core/Skill/Scanning/SkillCatalogScanner.cs` (edit) — multi-root scan and namespacing.
- `src/backend/Eling.Core/Skill/ISkillService.cs`, `SkillService.cs` (edit) — guards, install, source filters.
- `src/backend/Eling.Core/Skill/Storage/ISkillStorage.cs`, `FileSystemSkillStorage.cs` (edit) — copy-into-catalog.
- `src/backend/Eling.Backend/SkillCatalogDirWatcher.cs` (edit) — watch all roots, create none but the catalog.
- `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs` (edit) — DTO source, store routes, filter.
- `src/backend/Eling.Backend/Mcp/Tools/SkillWriteTool.cs`, `SkillStoreTool.cs` (new), `SkillReadTool` (edit) — `skill_install`, `skill_store_sync`, search filter.
- `src/backend/Eling.Backend/Tools/ToolCatalog.cs` (edit) — register new tools.
- `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`, `Mcp/McpServiceExtensions.cs` (edit) — DI.

Frontend:

- `src/frontend/Eling.Dashboard/src/lib/types.ts` (edit) — `source` on skill types, store repository type.
- `src/frontend/Eling.Dashboard/src/app/dashboard/skills/SkillsList.tsx`, `SkillCard.tsx`, `SkillDetailPanel.tsx` (edit), `StorePanel.tsx` (new).

Tests:

- `tests/Eling.Core.Tests/SkillSourceDiscoveryTests.cs`, `SkillPathResolverTests.cs`, `SkillStoreConfigTests.cs`, `SkillStoreSyncTests.cs` (new).
- `tests/Eling.Core.Tests/SqliteSkillIndexTests.cs`, `SkillCatalogScannerTests.cs`, `SkillServiceTests.cs` (edit).
- `tests/Eling.Backend.Tests/SkillApiTests.cs`, `SkillCatalogDirWatcherTests.cs` (edit).
- `src/frontend/Eling.Dashboard/src/app/dashboard/skills/skills.test.tsx` (edit).

Two phases: Tasks 1–7 deliver local sources; Tasks 8–13 deliver the store on the same schema. Each task is independently reviewable.

---

## Phase A — Local agentic sources

### Task 1: Discover local skill sources

**Files:**
- Create: `src/backend/Eling.Core/Scope/SkillSourceDescriptor.cs`
- Create: `src/backend/Eling.Core/Scope/SkillSourceDiscovery.cs`
- Test: `tests/Eling.Core.Tests/SkillSourceDiscoveryTests.cs`

**Interfaces:**
- Consumes: `SkillCatalogPaths` (catalog root).
- Produces: `public sealed record SkillSourceDescriptor(string Key, string RootPath);`
- Produces: `public static IReadOnlyList<SkillSourceDescriptor> SkillSourceDiscovery.Discover(string? userHome = null, IEnumerable<string>? extraRoots = null)`

- [ ] **Step 1: Write the failing tests**

`tests/Eling.Core.Tests/SkillSourceDiscoveryTests.cs`:

```csharp
using Eling.Core.Scope;
using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillSourceDiscoveryTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "eling-home-" + Guid.NewGuid().ToString("N"));

    private void WriteSkill(string root, string name)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: {name}\ndescription: d\n---\n# {name}\n");
    }

    [Fact]
    public void Discovers_only_skill_shaped_folders_under_the_home()
    {
        WriteSkill(Path.Combine(_home, ".config", "opencode", "skills"), "alpha");
        WriteSkill(Path.Combine(_home, ".claude", "skills"), "beta");
        Directory.CreateDirectory(Path.Combine(_home, ".gemini", "skills", "notes")); // no SKILL.md
        WriteSkill(Path.Combine(_home, ".agents", "skills"), "managed");              // catalog, excluded

        var sources = SkillSourceDiscovery.Discover(_home);

        Assert.Equal(["claude", "opencode"], sources.Select(s => s.Key).ToArray());
        Assert.Equal(Path.GetFullPath(Path.Combine(_home, ".claude", "skills")), sources[0].RootPath);
    }

    [Fact]
    public void Extra_roots_are_included_with_derived_keys()
    {
        var extra = Path.Combine(_home, "custom-agent", "skills");
        WriteSkill(extra, "gamma");

        var sources = SkillSourceDiscovery.Discover(_home, [extra]);

        Assert.Contains(sources, s => s.Key == "custom-agent" && s.RootPath == Path.GetFullPath(extra));
    }

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillSourceDiscoveryTests"`
Expected: FAIL (SkillSourceDiscovery does not exist).

- [ ] **Step 3: Implement**

`SkillSourceDescriptor.cs`:

```csharp
namespace Eling.Core.Scope;

/// <summary>A local agentic skill source root discovered under the user home.</summary>
public sealed record SkillSourceDescriptor(string Key, string RootPath);
```

`SkillSourceDiscovery.cs`: enumerate immediate subdirectories of the home and of `<home>/.config`; for each `<agent>`, test `<agent>/skills`; skip the catalog (`<home>/.agents/skills`); keep a root only when at least one immediate child directory contains `SKILL.md`. Key = kebab-case of the agent segment (lowercase, non-alphanumerics collapsed to `-`, trimmed). Add `extraRoots` with key derived the same way from the root's parent folder name; de-duplicate by full path; return sorted by key ordinal. Never create directories.

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS (2 tests).

- [ ] **Step 5: Commit**

`git add` the three files; `git commit -m "feat(skills): discover local agentic skill sources"`.

---

### Task 2: Provenance columns in the skill index

**Files:**
- Modify: `src/backend/Eling.Core/Skill/Storage/ISkillIndex.cs`
- Modify: `src/backend/Eling.Core/Skill/Storage/SqliteSkillIndex.cs`
- Test: `tests/Eling.Core.Tests/SqliteSkillIndexTests.cs`

**Interfaces:**
- Consumes: `SkillSource(string? Upstream, bool Tracked)`.
- Produces: `public sealed record SkillRowPath(string BodyPath, string SourceUpstream, string? SourceRoot);`
- Changes: `Task AdoptExternalScanResultAsync(Skill skill, string? bodyPath = null, string? sourceRoot = null);`
- Changes: `Task<IReadOnlyDictionary<string, SkillRowPath>> ListPathsAsync();`

- [ ] **Step 1: Write the failing tests**

Append to `SqliteSkillIndexTests`:

```csharp
[Fact]
public async Task AdoptExternal_round_trips_source_and_root()
{
    var index = new SqliteSkillIndex(_dbPath);
    var root = Path.Combine(Path.GetTempPath(), "agent-root-" + Guid.NewGuid().ToString("N"));
    var skill = new Skill("demo", "d", "b", source: new SkillSource("opencode", true));

    await index.AdoptExternalScanResultAsync(skill, "skills/demo/SKILL.md", root);

    var row = await index.GetByNameAsync("demo");
    Assert.NotNull(row);
    Assert.Equal("opencode", row!.Source!.Upstream);
    Assert.True(row.Source.Tracked);
    var paths = await index.ListPathsAsync();
    Assert.Equal("opencode", paths["demo"].SourceUpstream);
    Assert.Equal(root, paths["demo"].SourceRoot);
}

[Fact]
public async Task Legacy_database_gains_source_columns_without_data_loss()
{
    Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
    await using (var connection = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
    {
        await connection.OpenAsync();
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE skills (
                id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE, description TEXT NOT NULL,
                body TEXT NOT NULL, body_path TEXT NOT NULL,
                origin TEXT NOT NULL DEFAULT 'eling' CHECK (origin IN ('eling','external')),
                trashed_at TEXT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
            INSERT INTO skills VALUES ('01legacy0000000000000000000','legacy','d','b','skills/legacy/SKILL.md','external',NULL,'2026-01-01T00:00:00+00:00','2026-01-01T00:00:00+00:00');
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    var index = new SqliteSkillIndex(_dbPath);
    var legacy = await index.GetByNameAsync("legacy");
    Assert.NotNull(legacy);
    Assert.Null(legacy!.Source);
    await index.AdoptExternalScanResultAsync(new Skill("fresh", "d", "b", source: new SkillSource("claude", true)), "skills/fresh/SKILL.md", "C:/root");
    Assert.Equal("claude", (await index.GetByNameAsync("fresh"))!.Source!.Upstream);
}
```

(Use the file's existing `_dbPath` field and `using Microsoft.Data.Sqlite;`.)

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SqliteSkillIndexTests"`
Expected: FAIL (no source columns / signature mismatch).

- [ ] **Step 3: Implement**

- Extend `CreateSkillsSql` with `source_upstream TEXT NOT NULL DEFAULT ''`, `source_tracked INTEGER NOT NULL DEFAULT 0`, `source_root TEXT NULL`.
- In schema init, after `CREATE TABLE IF NOT EXISTS`, run `PRAGMA table_info(skills)` and `ALTER TABLE skills ADD COLUMN ...` for each missing new column (idempotent migration).
- Extend the upsert to write the three columns from `skill.Source` and the `sourceRoot` argument; extend every hydrate SELECT (row read, FTS delete rows, rebuild carry rows, trash rows) to read them.
- Row mapper: `source: string.IsNullOrEmpty(row.SourceUpstream) ? null : new SkillSource(row.SourceUpstream, row.SourceTracked != 0)`.
- `ListPathsAsync` returns `SkillRowPath` per name.
- Fix all callers so the solution compiles (scanner missing detection in Task 4; keep it compiling now by adapting the current single-root use to `row.BodyPath`).

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS, including the two new tests.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): persist source provenance in the skill index"`.

---

### Task 3: Source-aware path resolver

**Files:**
- Create: `src/backend/Eling.Core/Skill/SkillPathResolver.cs`
- Test: `tests/Eling.Core.Tests/SkillPathResolverTests.cs`

**Interfaces:**
- Produces: `public static string? SkillPathResolver.Resolve(string? sourceUpstream, string? sourceRoot, string bodyPath)`
- Semantics: empty upstream → `SkillCatalogPaths.SkillsDirectory` base; non-empty upstream with blank root → `null`; otherwise the root base. Always `Path.GetFullPath`, normalizing `/` to the platform separator.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(null, null, "skills/a/SKILL.md")]
[InlineData("", null, "skills/a/SKILL.md")]
public void Catalog_rows_resolve_under_the_catalog(string? upstream, string? root, string body)
{
    var resolved = SkillPathResolver.Resolve(upstream, root, body);
    Assert.Equal(Path.GetFullPath(Path.Combine(SkillCatalogPaths.SkillsDirectory, "skills", "a", "SKILL.md")), resolved);
}

[Fact]
public void Sourced_rows_resolve_under_their_root()
{
    var root = Path.Combine(Path.GetTempPath(), "agent-root");
    Assert.Equal(Path.GetFullPath(Path.Combine(root, "skills", "a", "SKILL.md")),
        SkillPathResolver.Resolve("opencode", root, "skills/a/SKILL.md"));
}

[Fact]
public void Sourced_rows_without_a_root_resolve_to_null()
    => Assert.Null(SkillPathResolver.Resolve("opencode", null, "skills/a/SKILL.md"));
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillPathResolverTests"`
Expected: FAIL (type missing).

- [ ] **Step 3: Implement**

```csharp
public static string? Resolve(string? sourceUpstream, string? sourceRoot, string bodyPath)
{
    var relative = bodyPath.Replace('/', Path.DirectorySeparatorChar);
    var root = string.IsNullOrEmpty(sourceUpstream) ? SkillCatalogPaths.SkillsDirectory : sourceRoot;
    return string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(Path.Combine(root, relative));
}
```

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): add source-aware skill path resolver"`.

---

### Task 4: Multi-root scan with namespacing

**Files:**
- Create: `src/backend/Eling.Core/Skill/ISkillSourceProvider.cs`
- Create: `src/backend/Eling.Core/Skill/CompositeSkillSourceProvider.cs`
- Modify: `src/backend/Eling.Core/Skill/Scanning/SkillCatalogScanner.cs`
- Test: `tests/Eling.Core.Tests/SkillCatalogScannerTests.cs`

**Interfaces:**
- Consumes: `SkillSourceDescriptor`, `SkillRowPath`, `SkillPathResolver`.
- Produces: `public interface ISkillSourceProvider { IReadOnlyList<SkillSourceDescriptor> GetSources(); }`
- Produces ctor: `SkillCatalogScanner(ISkillIndex index, ISkillSourceProvider sourceProvider, ILogger<SkillCatalogScanner>? logger = null)` (the existing `(index, catalogRoot, logger)` ctor stays and means catalog-only).
- Behavior: namespacing `base`, `base-<key>`, `base-<key>-2`, …; failures recorded with a reason naming the winning source; missing detection skips absent roots.

- [ ] **Step 1: Write the failing tests**

Add to `SkillCatalogScannerTests` (helpers already exist: `WriteElingSkill`, `ExternalDoc`):

```csharp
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
    var namespaced = await index.GetByNameAsync("code-review-opencode");
    Assert.NotNull(namespaced);
    Assert.Equal(SkillOrigin.External, namespaced!.Origin);
    Assert.Equal("opencode", namespaced.Source!.Upstream);
    Assert.NotNull(await index.GetByNameAsync("unique-helper"));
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
    // Adopt a row with source "gone" and a null root directly through the index,
    // then scan: missing detection must leave it alone (no resolver, no deletion).
    var index = NewIndex();
    await index.AdoptExternalScanResultAsync(
        new Skill("orphan", "d", "b", source: new SkillSource("gone", true)), "skills/orphan/SKILL.md", sourceRoot: null);
    await NewScanner(index).ScanAsync();
    Assert.NotNull(await index.GetByNameAsync("orphan"));
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillCatalogScannerTests"`
Expected: FAIL (ctor/type missing).

- [ ] **Step 3: Implement**

Refactor `ScanAsync` into an ordered loop over the catalog root and `sourceProvider.GetSources()`; keep one claimed-name set seeded from the active + trashed index. Extract `UniqueName(baseName, sourceKey, claimed)`. Pass `sourceRoot` to `AdoptExternalScanResultAsync` for sourced rows and `new SkillSource(key, true)` as the aggregate source. Missing detection iterates `ListPathsAsync` and resolves through `SkillPathResolver`, skipping rows whose root does not exist. `CompositeSkillSourceProvider` concatenates local discovery with store roots (Task 8 wires it; for now it takes `IEnumerable<SkillSourceDescriptor>`).

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS, all existing scanner tests unchanged plus the two new ones.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): scan multiple agentic source roots with namespacing"`.

---

### Task 5: Read-only guards and copy-adopt

**Files:**
- Modify: `src/backend/Eling.Core/Skill/ISkillService.cs`, `SkillService.cs`
- Modify: `src/backend/Eling.Core/Skill/Storage/ISkillStorage.cs`, `FileSystemSkillStorage.cs`
- Test: `tests/Eling.Core.Tests/SkillServiceTests.cs`

**Interfaces:**
- Produces: `Task<Skill> CopyIntoCatalogAsync(string name, string sourceFolder, SkillSource source, CancellationToken ct = default);` on `ISkillStorage`/`FileSystemSkillStorage`.
- Changes `DeleteAsync(string name)`: refuses when the row's `Source` has a non-empty upstream, throwing `SkillReadOnlyException` naming the source.
- Changes `AdoptAsync(string name, CancellationToken ct)`: refuses store provenance (`SkillReadOnlyException`); for local source provenance copies via `CopyIntoCatalogAsync` and re-indexes as Eling, leaving the original.

- [ ] **Step 1: Write the failing tests**

Add to `SkillServiceTests` (follow the file's existing temp-root fixtures):

```csharp
[Fact]
public async Task Delete_refuses_sourced_external_skills()
{
    // index a sourced row (agent root with SKILL.md), then:
    await Assert.ThrowsAsync<SkillReadOnlyException>(() => service.DeleteAsync("helper"));
    Assert.NotNull(await index.GetByNameAsync("helper"));
}

[Fact]
public async Task Adopt_refuses_store_provenance()
{
    // row with Source = new SkillSource("store:official", true)
    await Assert.ThrowsAsync<SkillReadOnlyException>(() => service.AdoptAsync("store-skill"));
}

[Fact]
public async Task Adopt_copies_local_sourced_skill_into_catalog_and_keeps_original()
{
    // agent root has helper/SKILL.md (no Eling frontmatter)
    var adopted = await service.AdoptAsync("helper");
    Assert.Equal(SkillOrigin.Eling, adopted.Skill.Origin);
    Assert.True(File.Exists(Path.Combine(catalogSkillsDir, "helper", "SKILL.md")));
    Assert.True(File.Exists(Path.Combine(agentRoot, "helper", "SKILL.md")));   // untouched
}
```

(Adapt `AdoptResult` member names to the real type when writing the tests.)

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillServiceTests"`
Expected: FAIL.

- [ ] **Step 3: Implement**

In `DeleteAsync`, load the row and throw `SkillReadOnlyException($"Skill '{name}' is sourced from '{upstream}' and is read-only: Eling never deletes it.")` when sourced. In `AdoptAsync`, branch on `row.Source?.Upstream`: `store:` → refuse; other non-empty → resolve the folder through `SkillPathResolver` and call `CopyIntoCatalogAsync` (recursive copy of the folder, then parse+rewrite Eling frontmatter with the preserved source, then `IndexAsync`); empty → existing in-place flow. `CopyIntoCatalogAsync` lives in `FileSystemSkillStorage` beside `SaveAsync` and reuses its atomic temp-folder-then-move write.

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): guard sourced skills and copy on adopt"`.

---

### Task 6: Watch every source root

**Files:**
- Modify: `src/backend/Eling.Backend/SkillCatalogDirWatcher.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs` (registration)
- Test: `tests/Eling.Backend.Tests/SkillCatalogDirWatcherTests.cs`

**Interfaces:**
- Produces ctor overload: `SkillCatalogDirWatcher(ISkillCatalogScanner scanner, MemoryChangeBroadcaster broadcaster, Func<IReadOnlyList<string>> rootsProvider, TimeSpan? interval = null, ILogger<SkillCatalogDirWatcher>? logger = null)`
- Existing `(scanner, broadcaster, string? skillsDirectory, TimeSpan?, ILogger?)` stays.
- Behavior: only the catalog directory may be created; other roots are watched only when they already exist; all events coalesce into one rescan + SSE broadcast.

- [ ] **Step 1: Write the failing tests**

Following the existing test patterns in the file:

```csharp
[Fact]
public void Start_does_not_create_absent_source_roots()
{
    var catalog = Path.Combine(_root, "agents", "skills");
    var absent = Path.Combine(_root, "opencode", "skills");
    using var watcher = new SkillCatalogDirWatcher(_scanner, _broadcaster,
        () => [catalog, absent], TimeSpan.FromMilliseconds(50));
    watcher.Start();
    Assert.True(Directory.Exists(catalog));
    Assert.False(Directory.Exists(absent));
}

[Fact]
public async Task File_event_in_source_root_triggers_rescan()
{
    // create source root + a SKILL.md folder, start, write a file, await scan count >= 1
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~SkillCatalogDirWatcherTests"`
Expected: FAIL.

- [ ] **Step 3: Implement**

Replace the single `FileSystemWatcher` field with a list; on `Start`, evaluate `rootsProvider` (or the single legacy path), create only the catalog dir, `FileSystemWatcher` per existing root; dispose all. Keep the dirty-flag drain unchanged.

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): watch every skill source root"`.

---

### Task 7: Source in DTOs, MCP list, and dashboard

**Files:**
- Modify: `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/SkillReadTool.cs`
- Modify: `src/frontend/Eling.Dashboard/src/lib/types.ts`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/skills/SkillsList.tsx`, `SkillCard.tsx`, `SkillDetailPanel.tsx`
- Test: `tests/Eling.Backend.Tests/SkillApiTests.cs`, `src/frontend/Eling.Dashboard/src/app/dashboard/skills/skills.test.tsx`

**Interfaces:**
- REST/MCP skill payloads gain `"source": { "upstream": "opencode", "tracked": true } | null`.
- Dashboard filter state: persisted `source` param with `all` | `managed` | upstream value.

- [ ] **Step 1: Write the failing tests**

Backend (`SkillApiTests`): index a sourced row and assert `GET /api/skills` JSON contains `"source":{"upstream":"opencode","tracked":true}` and that a catalog row has `"source":null`.

Frontend (`skills.test.tsx`): render the list with a mocked response containing one sourced item; assert the card shows the `opencode` badge. (The source filter control is Task 10, where the REST filter exists.)

- [ ] **Step 2: Run to verify they fail**

Run: backend filter and `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/skills/skills.test.tsx`.
Expected: FAIL both.

- [ ] **Step 3: Implement**

Add `Source` to the DTO mapping (`SkillListItemDto.From`) and to the MCP list projection. In the dashboard add the `source` field to `SkillListItem`, render a badge when non-null, and add a source `<select>` beside the origin filter, deriving options from loaded items plus `managed`.

- [ ] **Step 4: Run to verify they pass**

Run both commands again; also `pnpm --filter eling-dashboard exec tsc --noEmit`. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(dashboard): show skill source badge and filter"`.

---

## Phase B — Skill store

### Task 8: Store repository configuration

**Files:**
- Create: `src/backend/Eling.Core/Skill/Store/SkillStoreRepository.cs`
- Create: `src/backend/Eling.Core/Skill/Store/SkillStoreConfigStore.cs`
- Modify: `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs` (CRUD routes)
- Modify: `src/backend/Eling.Core/Scope/ElingPaths.cs` if a named path helper is needed
- Test: `tests/Eling.Core.Tests/SkillStoreConfigTests.cs`

**Interfaces:**
- Produces: `public sealed record SkillStoreRepository(string Key, string Url, string? Ref = null, string? PathFilter = null, bool Enabled = true);`
- Produces: `SkillStoreConfigStore(string? configPath = null)` with `ListAsync`, `AddAsync`, `UpdateAsync`, `RemoveAsync`, `CacheRoot`, `ResolveCachePath(string key)`.
- Default config file: `<dataDir>/skill-store.json`; cache: `<dataDir>/skill-store/<key>/`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task Repositories_round_trip_and_reject_duplicate_keys()
{
    var store = new SkillStoreConfigStore(_configPath);
    await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));
    Assert.Single(await store.ListAsync());
    await Assert.ThrowsAsync<SkillConflictException>(() =>
        store.AddAsync(new SkillStoreRepository("official", "https://example.com/other.git")));
}

[Fact]
public async Task Remove_drops_the_entry()
{
    var store = new SkillStoreConfigStore(_configPath);
    await store.AddAsync(new SkillStoreRepository("official", "https://example.com/skills.git"));
    Assert.True(await store.RemoveAsync("official"));
    Assert.Empty(await store.ListAsync());
}
```

Add a validation test: a key that is not kebab-case, or a URL that is neither `https://` nor an absolute local path, throws `SkillValidationException`.

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillStoreConfigTests"`
Expected: FAIL.

- [ ] **Step 3: Implement**

JSON file with `System.Text.Json`, atomic write (write `*.tmp`, then `File.Move(overwrite: true)`), guarded by a `SemaphoreSlim`. Validate key with `Skill.ValidateName`; validate URL scheme. Add the four routes to `SkillEndpoints` (`/store/repositories`).

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): add store repository configuration"`.

---

### Task 9: Fetch repositories and index them

**Files:**
- Create: `src/backend/Eling.Core/Skill/Store/ISkillStoreService.cs`
- Create: `src/backend/Eling.Core/Skill/Store/SkillStoreService.cs`
- Create: `src/backend/Eling.Core/Skill/Store/SkillStoreSyncReport.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/SkillStoreTool.cs`
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs`
- Modify: `src/backend/Eling.Core/Skill/CompositeSkillSourceProvider.cs` (append store roots)
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`, `Mcp/McpServiceExtensions.cs`
- Modify: `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs` (`POST /store/refresh`)
- Test: `tests/Eling.Core.Tests/SkillStoreSyncTests.cs`

**Interfaces:**
- Produces: `public sealed record SkillStoreSyncReport(int Refreshed, int Failed, IReadOnlyList<string> Errors);`
- Produces: `public interface ISkillStoreService { Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default); }`
- Produces MCP tool `skill_store_sync` (no parameters) in the skills group; orchestrates `SyncAsync()` then `scanner.ScanAsync()`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task Sync_fetches_a_configured_repo_and_the_scan_indexes_its_skills()
{
    // create a temp git repo:
    //   git init; write skills/demo/SKILL.md; git add .; git -c user.email=t@t -c user.name=t commit -m init
    var config = new SkillStoreConfigStore(configPath);
    await config.AddAsync(new SkillStoreRepository("official", repoPath));   // local path allowed for tests
    var store = new SkillStoreService(config);
    var report = await store.SyncAsync();
    Assert.Equal(1, report.Refreshed);

    var index = new SqliteSkillIndex(dbPath);
    // Define the same small FixedSources helper used in Task 4 in this test class.
    var scanner = new SkillCatalogScanner(index, new FixedSources(
        new SkillSourceDescriptor("store-official", config.ResolveCachePath("official"))));
    await scanner.ScanAsync();
    var row = await index.GetByNameAsync("demo");
    Assert.Equal("store:official", row!.Source!.Upstream);
}

[Fact]
public async Task Failed_fetch_keeps_the_previous_snapshot()
{
    // sync once against a valid repo, then delete it, sync again:
    Assert.Equal(1, report2.Failed);
    Assert.True(Directory.Exists(config.ResolveCachePath("official")));
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillStoreSyncTests"`
Expected: FAIL.

- [ ] **Step 3: Implement**

`SkillStoreService.SyncAsync`: for each enabled repository, `git clone --depth 1 [--branch <ref>] <url> <cache>` when the cache has no `.git`, else `git -C <cache> fetch --depth 1 origin [<ref>]` + `git -C <cache> reset --hard FETCH_HEAD`. `ProcessStartInfo("git")` with `ArgumentList` (no shell), 120 s timeout, stderr captured. Success increments `Refreshed`; failure records `<key>: <stderr first line>` and leaves the cache untouched. `CompositeSkillSourceProvider` appends `store-<key>` descriptors for enabled repos whose cache exists. Register `SkillStoreService`, wire `CompositeSkillSourceProvider` into the scanner, and register the tool in `ToolCatalog` (skills group).

- [ ] **Step 4: Run to verify it passes**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): sync configured store repositories"`.

---

### Task 10: Search filter across sources

**Files:**
- Modify: `src/backend/Eling.Core/Skill/ISkillService.cs`, `SkillService.cs`
- Modify: `src/backend/Eling.Core/Skill/Storage/ISkillIndex.cs`, `SqliteSkillIndex.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/SkillReadTool.cs` (`skill_search` gains `source`)
- Modify: `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs` (`GET /api/skills?source=`)
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/skills/SkillsList.tsx` (source filter control)
- Test: `tests/Eling.Core.Tests/SqliteSkillIndexTests.cs`, `tests/Eling.Backend.Tests/SkillApiTests.cs`, `src/frontend/Eling.Dashboard/src/app/dashboard/skills/skills.test.tsx`

**Interfaces:**
- Changes: `SearchAsync(string query, string? origin = null, int limit = 10, string? tag = null, string? source = null)`
- Changes: `ListAsync(bool includeTrashed, string? origin, int page = 1, int pageSize = 20, string sort = "name", string? source = null)`
- Semantics: `null`/`all` → no filter; `managed` → `source_upstream = ''`; `store` → `source_upstream LIKE 'store:%'`; any other value → exact `source_upstream` (and `store:<key>` for a bare key).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task Search_filters_by_source_without_network()
{
    // index a catalog row, a local sourced row, and a store row
    var storeHits = await index.SearchAsync("helper", source: "store");
    Assert.All(storeHits, h => Assert.StartsWith("store:", (await index.GetByNameAsync(h.Name))!.Source!.Upstream));
    var managedHits = await index.SearchAsync("helper", source: "managed");
    Assert.DoesNotContain(managedHits, h => h.Name == "store-helper");
}
```

Backend API test: `GET /api/skills?source=opencode` returns only the opencode-sourced item.

Frontend test: choosing `opencode` in the source filter requests `?source=opencode` (mocked fetch).

- [ ] **Step 2: Run to verify it fails**

Run: core filter and backend filter. Expected: FAIL.

- [ ] **Step 3: Implement**

Add the `source` parameter through service → index, building the SQL predicate (`= ''`, `LIKE 'store:%'`, `= 'store:<key>'`, `= <value>`) next to the origin filter. Add the MCP parameter and the REST query parameter with validation (`all`, `local`, `store`, or a known upstream → 400 otherwise).

- [ ] **Step 4: Run to verify it passes**

Run: both filters. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): filter skill search by source"`.

---

### Task 11: Install a store skill

**Files:**
- Modify: `src/backend/Eling.Core/Skill/ISkillService.cs`, `SkillService.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/SkillWriteTool.cs` (`skill_install`)
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs`
- Modify: `src/backend/Eling.Backend/Endpoints/SkillEndpoints.cs` (`POST /{id}/install`)
- Test: `tests/Eling.Core.Tests/SkillServiceTests.cs`, `tests/Eling.Backend.Tests/SkillApiTests.cs`

**Interfaces:**
- Produces: `Task<Skill> InstallFromStoreAsync(string name, CancellationToken ct = default);`
- Guards: row must carry `store:` provenance (`SkillValidationException` otherwise); name must be free (`SkillConflictException`); caps 200 files / 5 MB; no path escapes.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task Install_copies_store_skill_into_catalog_as_external_with_tag()
{
    var installed = await service.InstallFromStoreAsync("demo");
    Assert.Equal(SkillOrigin.External, installed.Origin);
    Assert.Equal("store:official", installed.Source!.Upstream);
    Assert.Contains("skill-store", installed.Tags);
    var file = Path.Combine(catalogSkillsDir, "demo", "SKILL.md");
    Assert.Contains("skill-store", await File.ReadAllTextAsync(file));
    await scanner.ScanAsync();
    Assert.Equal("store:official", (await index.GetByNameAsync("demo"))!.Source!.Upstream);
}

[Fact]
public async Task Install_refuses_an_occupied_name()
{
    await Assert.ThrowsAsync<SkillConflictException>(() => service.InstallFromStoreAsync("code-review"));
}

[Fact]
public async Task Adopt_refuses_installed_store_skills()
{
    await Assert.ThrowsAsync<SkillReadOnlyException>(() => service.AdoptAsync("demo"));
}

[Fact]
public async Task Install_refuses_an_oversized_store_folder()
{
    // create a cached store skill with more files than the cap allows
    await Assert.ThrowsAsync<SkillValidationException>(() => service.InstallFromStoreAsync("huge"));
    Assert.False(Directory.Exists(Path.Combine(catalogSkillsDir, "huge")));
}
```

- [ ] **Step 2: Run to verify it fails**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~SkillServiceTests"`
Expected: FAIL.

- [ ] **Step 3: Implement**

Resolve the store row's folder through `SkillPathResolver`; validate the folder (file count/size, every path inside the folder); refuse occupied names via `IsNameTakenAsync`; copy to `~/.agents/skills/{name}`; parse SKILL.md, add the `skill-store` tag, set `source` (upstream `store:<repoKey>`, tracked true), write it back, then `AdoptExternalScanResultAsync` with the catalog body path. Wrap it as the `skill_install` tool and REST route.

- [ ] **Step 4: Run to verify it passes**

Run: core and backend filters. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(skills): install store skills into the catalog"`.

---

### Task 12: Dashboard store panel

**Files:**
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/skills/StorePanel.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/skills/SkillsList.tsx`, `SkillDetailPanel.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/lib/types.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/skills/skills.test.tsx`

**Interfaces:**
- Consumes: `GET/POST/PUT/DELETE /api/skills/store/repositories`, `POST /api/skills/store/refresh`, `POST /api/skills/{id}/install`.
- Produces: repository list UI with enable toggle, add/remove, refresh + snapshot age; install button only on store-sourced rows.

- [ ] **Step 1: Write the failing tests**

Mock `fetch` (the file's existing pattern): assert the panel renders the configured repository keys, clicking refresh posts to `/store/refresh`, and the install action appears for a `store:`-sourced item but not for a catalog item.

- [ ] **Step 2: Run to verify it fails**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/skills/skills.test.tsx`
Expected: FAIL.

- [ ] **Step 3: Implement**

`StorePanel` fetching the repository list; extend the detail panel with the install action guarded by `source?.upstream?.startsWith("store:")`; add types.

- [ ] **Step 4: Run to verify it passes**

Run the vitest command and `pnpm --filter eling-dashboard exec tsc --noEmit`. Expected: PASS.

- [ ] **Step 5: Commit**

`git commit -m "feat(dashboard): add the skill store panel"`.

---

### Task 13: Living docs and full verification

**Files:**
- Modify: `docs/artifact-subsystems.md` (skill subsystem row)
- Modify: `docs/superpowers/specs/2026-11-24-opencode-external-skills-design.md` (record what shipped, if it differs from the design)

- [ ] **Step 1: Update `docs/artifact-subsystems.md`**

Add the new source/store boundaries to the skill subsystem entry (one short paragraph: multi-root external sources, provenance columns, store install semantics).

- [ ] **Step 2: Record shipped deltas in the spec**

If any implementation detail differs from the design (tool names, columns, route names), append a short "Implementation notes" section to the spec. Do not rewrite the original decisions.

- [ ] **Step 3: Run the full verification**

Run:
- `dotnet test Eling.slnx`
- `pnpm --filter eling-dashboard exec vitest run`
- `pnpm --filter eling-dashboard exec tsc --noEmit`

Expected: all green. If the pre-commit hook fails on an unrelated flaky test, re-run once and report it; never bypass the hook.

- [ ] **Step 4: Commit**

`git commit -m "docs: record agentic skill sources and store"`.
