# Multi-Id memory_get / memory_delete — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `memory_get` and `memory_delete` accept a multi-id `ids` array in addition to their existing single `id`, with per-id batch results and a non-breaking single-id path.

**Architecture:** Both tools keep their C# method names but change signatures to `Task<MemoryGetResult> GetByIdAsync(string? id, IReadOnlyList<string>? ids, string scope, string? project)` and `Task<MemoryDeleteResult> DeleteAsync(string? id, IReadOnlyList<string>? ids, string scope, string? project)`. A call with only `id` returns the legacy payload in the result's `Single` field; a call with only `ids` returns the new per-id batch DTO in the result's `Batch` field. Each tool's current single-id scope resolution is extracted to a private helper; the batch path loops over ids calling the helper, collects per-id errors, and for delete runs coordinator notify + index rebuild once per batch.

**Tech Stack:** .NET 10, C# 14, ModelContextProtocol SDK, xUnit, hand-rolled fakes (repo convention in `tests/Eling.Backend.Tests/`).

**Spec:** `docs/superpowers/specs/2026-12-04-multi-id-memory-tools-design.md`

## Global Constraints

- No new `[McpServerTool]` names; only parameter and description additions. `ToolCatalogTests.Catalog_ContainsEveryRegisteredMcpServerTool` and `AllTools_BelongToKnownGroups` keep passing unchanged.
- No ValueTuple usage anywhere; batch DTOs are records (repo convention: `CodeOrganizationConventionTests.NoTuples_BeyondAllowlist`).
- Multi-parameter record constructors are chopped one parameter per line (`MultiParameterRecords_AreChoppedOnePerLine`).
- External CLI commands only via CliWrap (`CliWrapConventionTests.ExternalCommands_DoNotUseProcessStart_BeyondAllowlist`) — no CLI is used here; listed so a later task does not add any.
- Batch cap: 50 ids per call, error message names the cap.
- Duplicate ids inside one batch: dedupe to unique ids, results emitted in input order.
- `id` + `ids` both provided, or neither: whole-call `ArgumentException` (not per-item).
- Per-item failure (malformed ULID, not found) is a per-item entry, never a whole-call throw, EXCEPT the `id`/`ids` conflict and cap checks.
- Run tests per-csproj, never solution-wide (`dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter ...`).
- Pre-commit hook builds the WORKING TREE — commit only when `git diff --cached --stat` contains no unrelated dirty files from sibling sessions.

## Review Focus

1. **`ids` with more than 50 entries** — whole-call error naming the cap; no partial batch.
2. **`id` and `ids` both non-empty** — whole-call error, no read, no delete, no notify.
3. **`ids` containing one malformed ULID among valid ones** — the malformed id becomes an error entry; the valid ones still resolve; the batch call does not throw.
4. **Duplicate ids in `ids`** — the underlying service is called once per unique id; results list each id in input order with matching payloads.
5. **Delete batch where every id is not found** — no coordinator notify, no index rebuild, `deleted` empty, `indexRebuilt` false.
6. **Delete batch with at least one real delete** — exactly one coordinator notify and exactly one index rebuild for the whole batch, not per id.

---

### Task 1: Batch DTOs + `memory_get` batch path

**Files:**
- Create: `src/backend/Eling.Backend/Dtos/MemoryBatchDtos.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/MemoryReadTool.cs:45-133` (GetByIdAsync signature, batch branch, helper extraction)
- Test: `tests/Eling.Backend.Tests/MemoryToolsTests.cs` (add `// ---------- MemoryReadTool.GetByIdAsync (multi-id) ----------` section before `// ---------- MemoryReadTool.ListAsync ----------`)

**Interfaces:**
- Produces:
  - `record MemoryGetItem(string Id, bool Found, ScopedMemoryDto? Memory, string? Error)`
  - `record MemoryBatchGetResponse(IReadOnlyList<MemoryGetItem> Results, IReadOnlyCollection<string> NotFound, IReadOnlyCollection<string> Errors)`
  - `record MemoryGetResult(ScopedMemoryDto? Single, MemoryBatchGetResponse? Batch)` — single path sets `Single`, batch path sets `Batch`.
  - `Task<MemoryGetResult> MemoryReadTool.GetByIdAsync(string? id, IReadOnlyList<string>? ids, string scope, string? project)` — the MCP wire shape is chosen by which of `id`/`ids` the caller supplied.
- Consumes: `MemoryReference`, `MemoryId.Parse`, `ScopedMemoryDto.From` (existing).

- [ ] **Step 1: Write the failing tests.**

Add to `tests/Eling.Backend.Tests/MemoryToolsTests.cs`, in the existing style (a fake `IMemoryService` with `Dictionary<MemoryId, Memory> Items`; `MemoryReadTool` constructed from it):

```csharp
[Fact]
public async Task GetByIdAsync_WithIds_MixedFoundAndNot_Found_ReturnsPerIdResults()
{
    var service = new FakeMemoryService();
    var found = new Memory(MemoryType.Fact, "present");
    var missing = MemoryId.NewId();
    service.Items[found.Id] = found;
    var tool = new MemoryReadTool(service);

    var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), missing.ToString() });

    Assert.NotNull(result.Batch);
    Assert.Equal(2, result.Batch!.Results.Count);
    Assert.True(result.Batch.Results[0].Found);
    Assert.Equal(found.Id.ToString(), result.Batch.Results[0].Id);
    Assert.False(result.Batch.Results[1].Found);
    Assert.Contains(missing.ToString(), result.Batch.NotFound);
}

[Fact]
public async Task GetByIdAsync_WithIds_ContainsMalformedId_MalformedIsErrorEntry()
{
    var service = new FakeMemoryService();
    var found = new Memory(MemoryType.Fact, "present");
    service.Items[found.Id] = found;
    var tool = new MemoryReadTool(service);

    var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), "not-a-valid-ulid" });

    Assert.Contains("not-a-valid-ulid", result.Batch!.Errors);
    Assert.Single(result.Batch.Results.Where(r => r.Found));
}

[Fact]
public async Task GetByIdAsync_WithDuplicateIds_EvaluatesOncePerUnique()
{
    var service = new FakeMemoryService();
    var found = new Memory(MemoryType.Fact, "present");
    service.Items[found.Id] = found;
    var tool = new MemoryReadTool(service);

    var result = await tool.GetByIdAsync(ids: new[] { found.Id.ToString(), found.Id.ToString() });

    Assert.Equal(2, result.Batch!.Results.Count);
    Assert.All(result.Batch.Results, r => Assert.True(r.Found));
}

[Fact]
public async Task GetByIdAsync_IdAndIdsBothProvided_ThrowsArgumentException()
{
    var service = new FakeMemoryService();
    var tool = new MemoryReadTool(service);
    var someId = MemoryId.NewId().ToString();

    await Assert.ThrowsAsync<ArgumentException>(() =>
        tool.GetByIdAsync(id: someId, ids: new[] { someId }));
}

[Fact]
public async Task GetByIdAsync_Over50Ids_ThrowsArgumentException()
{
    var service = new FakeMemoryService();
    var tool = new MemoryReadTool(service);
    var ids = Enumerable.Repeat(MemoryId.NewId().ToString(), 51).ToList();

    await Assert.ThrowsAsync<ArgumentException>(() =>
        tool.GetByIdAsync(ids: ids));
}

[Fact]
public async Task GetByIdAsync_WithoutIds_SinglePathUnchanged()
{
    var service = new FakeMemoryService();
    var found = new Memory(MemoryType.Fact, "present");
    service.Items[found.Id] = found;
    var tool = new MemoryReadTool(service);

    var result = await tool.GetByIdAsync(found.Id.ToString());

    Assert.NotNull(result.Single);
    Assert.Equal(found.Id.ToString(), result.Single!.Id);
}
```

`GetByIdAsync_WithoutIds_SinglePathUnchanged` pins the non-breaking contract: `result.Single` carries the exact same payload as today's `ScopedMemoryDto?`. After Task 1 step 4's signature change, this test asserts on `result.Single` instead of the bare return value.

- [ ] **Step 2: Run the new tests to verify they fail.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~MemoryToolsTests&FullyQualifiedName~GetByIdAsync_WithIds"`
Expected: FAIL (`ids` parameter not found on `GetByIdAsync`).

- [ ] **Step 3: Create the batch DTOs in `src/backend/Eling.Backend/Dtos/MemoryBatchDtos.cs`.**

Five records, chopped one parameter per line:

```csharp
public record MemoryGetItem(
    string Id,
    bool Found,
    ScopedMemoryDto? Memory,
    string? Error);

public record MemoryBatchGetResponse(
    IReadOnlyList<MemoryGetItem> Results,
    IReadOnlyCollection<string> NotFound,
    IReadOnlyCollection<string> Errors);

public record MemoryGetResult(
    ScopedMemoryDto? Single,
    MemoryBatchGetResponse? Batch);

public record MemoryDeleteItem(
    string Id,
    bool Deleted,
    string? Scope,
    string? Error);

public record MemoryBatchDeleteResponse(
    IReadOnlyList<MemoryDeleteItem> Results,
    IReadOnlyCollection<string> Deleted,
    IReadOnlyCollection<string> NotDeleted,
    bool IndexRebuilt);

public record MemoryDeleteResult(
    bool Single,
    MemoryBatchDeleteResponse? Batch);
```

Task 1 uses the three `Memory*Get*` records; Task 2 uses the three `Memory*Delete*` records. All DTOs live in this one file.

- [ ] **Step 4: Refactor `MemoryReadTool.GetByIdAsync` into a single-id helper + batch branch.**

- Extract the entire current body (lines 51-127) into a `private async Task<ScopedMemoryDto?> GetByIdSingleAsync(string id, string scope, string? project)`.
- `GetByIdAsync` signature becomes `public async Task<MemoryGetResult> GetByIdAsync(string? id, IReadOnlyList<string>? ids, string scope, string? project)` — `id` is now nullable; validation decides which branch runs.
- Validation at the top: `id` non-empty AND `ids` non-empty → `ArgumentException("Provide 'id' or 'ids', not both.", nameof(id))`; both empty → `ArgumentException("Provide 'id' or 'ids'.", nameof(id))`; `ids` count > 50 → `ArgumentException($"At most 50 ids per call. {ids.Count} supplied.")`.
- Single branch (`ids` is null): `return new MemoryGetResult(await GetByIdSingleAsync(id!, scope, project), null)`.
- Batch branch (`ids` non-null): dedupe `ids` to unique strings preserving first-occurrence order; for each unique id, try `MemoryId.Parse` (catch → error entry with the raw id), then `GetByIdSingleAsync(parsedId.ToString(), scope, project)`; assemble `Results` in the ORIGINAL input order with `Found`, `Memory`, `Error`; `NotFound` = ids where the lookup returned null; `Errors` = ids where parsing failed; return `new MemoryGetResult(null, batch)`.

- [ ] **Step 5: Run the new tests to verify they pass.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~MemoryToolsTests&FullyQualifiedName~GetByIdAsync"`
Expected: PASS. Pre-existing single-id tests keep passing because they call `GetByIdAsync(id)` with `ids` left null; their assertions now read `result.Single` — update those assertions in this task's commit (Task 3 step 1 confirms none remain stale).

- [ ] **Step 6: Commit.**

```bash
git add src/backend/Eling.Backend/Dtos/MemoryBatchDtos.cs src/backend/Eling.Backend/Mcp/Tools/MemoryReadTool.cs tests/Eling.Backend.Tests/MemoryToolsTests.cs
git commit -m "feat(mcp): memory_get accepts ids batch with per-id results"
```

---

### Task 2: `memory_delete` batch path

**Files:**
- Modify: `src/backend/Eling.Backend/Dtos/MemoryBatchDtos.cs` (append delete DTOs)
- Modify: `src/backend/Eling.Backend/Mcp/Tools/MemoryWriteTool.cs:192-261` (DeleteAsync signature, batch branch, helper extraction)
- Test: `tests/Eling.Backend.Tests/MemoryToolsTests.cs` (add `// ---------- MemoryWriteTool.DeleteAsync (multi-id) ----------` section before `// ---------- MemoryReadTool.ListAsync ----------`)

**Interfaces:**
- Produces:
  - `record MemoryDeleteItem(string Id, bool Deleted, string? Error)`
  - `record MemoryBatchDeleteResponse(IReadOnlyList<MemoryDeleteItem> Results, IReadOnlyCollection<string> Deleted, IReadOnlyCollection<string> NotDeleted, bool IndexRebuilt)`
  - `record MemoryDeleteResult(bool Single, MemoryBatchDeleteResponse? Batch)`
  - `Task<MemoryDeleteResult> MemoryWriteTool.DeleteAsync(string? id, IReadOnlyList<string>? ids, string scope, string? project)` — single path sets `Single` to the deleted bool, batch path sets `Batch`.
- Consumes: `MemoryGetResult` pattern from Task 1; `INotifyCoordinator` / existing `_notifier.NotifyAsync("coordinator")`; `_memory.RebuildIndexAsync()`; `_scoped.RebuildIndexAsync(scope)`; `_scoped.RebuildProjectIndexAsync(targetRoot)`.

- [ ] **Step 1: Write the failing tests.**

Same style as Task 1. The fake `IMemoryService` already records `RebuildIndexCalled`; add a fake notifier that increments a `NotifyCount` property (see Task 2 step 5), and add a malformed-id case alongside the "error entry" case.

```csharp
[Fact]
public async Task DeleteAsync_WithIds_MixedDeletedAndMissing_ReturnsPerIdResults()
{
    var service = new FakeMemoryService();
    var present = new Memory(MemoryType.Fact, "to delete");
    var missing = MemoryId.NewId();
    service.Items[present.Id] = present;
    var tool = new MemoryWriteTool(service);

    var result = await tool.DeleteAsync(ids: new[] { present.Id.ToString(), missing.ToString() });

    Assert.NotNull(result.Batch);
    Assert.True(result.Batch!.Results[0].Deleted);
    Assert.False(result.Batch!.Results[1].Deleted);
    Assert.Contains(missing.ToString(), result.Batch!.NotDeleted);
    Assert.Single(service.Items);
}

[Fact]
public async Task DeleteAsync_WithIds_NoneDeleted_SkipsNotifyAndRebuild()
{
    var service = new FakeMemoryService();
    var missing = MemoryId.NewId();
    var tool = new MemoryWriteTool(service);

    var result = await tool.DeleteAsync(ids: new[] { missing.ToString() });

    Assert.False(result.Batch!.IndexRebuilt);
    Assert.Empty(result.Batch!.Deleted);
    Assert.Equal(0, service.NotifyCount);
    Assert.False(service.RebuildIndexCalled);
}

[Fact]
public async Task DeleteAsync_WithIds_AtLeastOneDeleted_NotifyAndRebuildExactlyOnce()
{
    var service = new FakeMemoryService();
    var a = new Memory(MemoryType.Fact, "a");
    var b = new Memory(MemoryType.Fact, "b");
    service.Items[a.Id] = a;
    service.Items[b.Id] = b;
    var tool = new MemoryWriteTool(service);

    var result = await tool.DeleteAsync(ids: new[] { a.Id.ToString(), b.Id.ToString() });

    Assert.Equal(1, service.NotifyCount);
    Assert.True(service.RebuildIndexCalled);
    Assert.Equal(2, result.Batch!.Deleted.Count);
}

[Fact]
public async Task DeleteAsync_WithIds_MalformedIdIsErrorEntry()
{
    var service = new FakeMemoryService();
    var a = new Memory(MemoryType.Fact, "a");
    service.Items[a.Id] = a;
    var tool = new MemoryWriteTool(service);

    var result = await tool.DeleteAsync(ids: new[] { a.Id.ToString(), "not-a-valid-ulid" });

    Assert.Equal("not-a-valid-ulid", result.Batch!.Results.Single(r => r.Id == "not-a-valid-ulid").Error);
    Assert.True(result.Batch!.Results.Single(r => r.Id == a.Id.ToString()).Deleted);
}

[Fact]
public async Task DeleteAsync_WithIds_NotInRequestedScope_FallsBackAcrossTiersAndReportsScope()
{
    var scoped = new GlobalOnlyDeleteService();
    var tool = new MemoryWriteTool(scoped);
    var id = MemoryId.NewId().ToString();

    var result = await tool.DeleteAsync(ids: new[] { id }, scope: "project");

    Assert.True(result.Batch!.Results[0].Deleted);
    Assert.Equal("global", result.Batch.Results[0].Scope);
    Assert.Equal(new[] { MemoryScopeKind.Project, MemoryScopeKind.ProjectLocal, MemoryScopeKind.Global }, scoped.TriedScopes);
}
```

`GlobalOnlyDeleteService` is a fake `IScopedMemoryService` (follow `FakeScopedMemoryService` in `tests/Eling.Backend.Tests/MemoryWriteToolProjectScopeTests.cs` for the member list; everything except `DeleteAsync` throws `NotImplementedException`):

```csharp
private sealed class GlobalOnlyDeleteService : IScopedMemoryService
{
    public readonly List<MemoryScopeKind> TriedScopes = [];

    public Task<bool> DeleteAsync(MemoryReference reference)
    {
        TriedScopes.Add(reference.Scope);
        return Task.FromResult(reference.Scope == MemoryScopeKind.Global);
    }

    // Cwd, Initialized, ProjectService, GlobalService, LocalService, ProjectRoot,
    // CanonicalRoot, ChainRoots, IsInitialized, HasOwnScope, RebuildIndexAsync,
    // RebuildProjectIndexAsync, ResolveAncestorProjectRoot, SaveToProjectAsync,
    // GetByIdAsync (both overloads), ListAsync, SearchAsync, UpdateAsync,
    // Copy/Move/Promote variants: NotImplementedException, as in FakeScopedMemoryService.
}

- [ ] **Step 2: Run the new tests to verify they fail.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~MemoryToolsTests&FullyQualifiedName~DeleteAsync_WithIds"`
Expected: FAIL (`ids` parameter not found on `DeleteAsync`).

- [ ] **Step 3: Add the delete DTOs to `MemoryBatchDtos.cs` (already created in Task 1 step 3).**

Task 1 step 3 already created `MemoryDeleteItem`, `MemoryBatchDeleteResponse`, and `MemoryDeleteResult` in the same file. If Task 1 was committed without them, add them here:

```csharp
public record MemoryDeleteItem(
    string Id,
    bool Deleted,
    string? Scope,
    string? Error);

public record MemoryBatchDeleteResponse(
    IReadOnlyList<MemoryDeleteItem> Results,
    IReadOnlyCollection<string> Deleted,
    IReadOnlyCollection<string> NotDeleted,
    bool IndexRebuilt);

public record MemoryDeleteResult(
    bool Single,
    MemoryBatchDeleteResponse? Batch);
```

- [ ] **Step 4: Refactor `MemoryWriteTool.DeleteAsync` into a single-id helper + batch branch.**

- Extract the current body into `private async Task<bool> DeleteSingleAsync(string id, string scope, string? project)` — same extraction pattern as Task 1 step 4.
- Signature: `public async Task<MemoryDeleteResult> DeleteAsync(string? id, IReadOnlyList<string>? ids, string scope = "project", string? project = null)` — `id` is now nullable.
- Same validation as Task 1 (conflict error, cap 50).
- Cross-tier resolution helper `private async Task<(bool Deleted, string? Tier)> DeleteResolvingTiersAsync(string id, string scope, string? project)`:
  - When `project` is non-empty: call `DeleteSingleAsync(id, scope, project)` only (explicit target, no fallback) and report `Scope = project` on success.
  - Otherwise: tier order = `[scope]` then the rest of `project-local, project, global` (dedup, case-insensitive); call `DeleteSingleAsync(id, tier, null)` for each; first `true` wins and returns that tier; `(false, null)` when none matched.
- Single branch (`ids` is null): `var r = await DeleteResolvingTiersAsync(id!, scope, project); return new MemoryDeleteResult(r.Deleted, null)`.
- Batch branch (`ids` non-null): dedupe preserving input order; per unique id: `MemoryId.Parse` (catch → error entry with the raw id), then `DeleteResolvingTiersAsync(parsedId.ToString(), scope, project)`; collect `Deleted` / `NotDeleted` lists and the actual tier per id into `MemoryDeleteItem.Scope`; `Results` in the original input order.
- Notify + rebuild once, only when `Deleted` is non-empty: `_notifier.NotifyAsync("coordinator")` then `_scoped?.RebuildIndexAsync(scope)` or `_memory.RebuildIndexAsync()` depending on the current branch (mirror the single path's choice). `IndexRebuilt` = whether that rebuild actually ran.
- Return `new MemoryDeleteResult(false, batch)`.

- [ ] **Step 5: Update the `FakeMemoryService` in `MemoryToolsTests.cs` to record notify count.**

The fake currently has no `NotifyAsync` member because `MemoryWriteTool` is constructed with just `IMemoryService` in these tests; the notifier comes from the DI overload. Read the `MemoryWriteTool` constructors at the top of the class (the file is 262 lines). For the "notify exactly once" assertion to be observable:
- Add `public int NotifyCount { get; set; }` to the fake.
- Add a small fake notifier that increments `NotifyCount` on `NotifyAsync("coordinator")`.
- Construct the tool through the notifier-aware constructor used elsewhere in the file so the fake notifier is wired in.
- `RebuildIndexCalled` already exists on the fake and is the rebuild-observation.

- [ ] **Step 6: Run the new tests to verify they pass.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~MemoryToolsTests&FullyQualifiedName~DeleteAsync"`
Expected: PASS, including every pre-existing single-id delete test updated to read `result.Single` instead of the bare bool (update those assertions in the same commit).

- [ ] **Step 7: Commit.**

```bash
git add src/backend/Eling.Backend/Dtos/MemoryBatchDtos.cs src/backend/Eling.Backend/Mcp/Tools/MemoryWriteTool.cs tests/Eling.Backend.Tests/MemoryToolsTests.cs
git commit -m "feat(mcp): memory_delete accepts ids batch with per-id results"
```

---

### Task 3: Convention + catalog + full suite green

**Files:**
- Modify: `tests/Eling.Backend.Tests/MemoryToolsTests.cs` (only if step 1 finds single-path assertions still reading the old return type)
- Modify: `src/backend/Eling.Backend/ToolCatalog.cs` (only if `AllTools_BelongToKnownGroups` or parity test fails — expected: no change, because no tool names changed)

**Interfaces:**
- Consumes: everything from Tasks 1-2.

- [ ] **Step 1: Run the convention and catalog tests.**

```bash
dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ConventionTests"
dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ToolCatalogTests"
```

Expected: PASS. If `AllTools_BelongToKnownGroups` complains, the fix is to confirm the five group constants are unchanged and no new group was introduced — a new group is out of scope and would mean this task's assumption (no catalog change) is wrong; stop and surface it.

- [ ] **Step 2: Run the whole memory tool test file.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~MemoryTools"`
Expected: PASS — this file includes every single-id regression test that must keep passing.

- [ ] **Step 3: Run the Backend test project.**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj`
Expected: PASS.

- [ ] **Step 4: Commit any follow-up test fixes.**

```bash
git add -A tests/Eling.Backend.Tests
git commit -m "test: multi-id memory tool regression + convention suite green"
```

Only when there are actual changes; skip when step 3 was already clean and step 1-2 committed nothing.
