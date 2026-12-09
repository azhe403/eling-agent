# Apiker Preset Agent Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Agents can list, save and delete Apiker presets, and `apiker_run` can run with one.

**Architecture:** Three MCP tools mirror the local preset REST surface through `ApikerPresetsStore`, a pure `ApikerPresetInputs.Merge` in `Eling.Core` turns a preset's inputs into run defaults, and `apiker_run` looks a preset up by id or name before resolving the request.

**Tech Stack:** .NET 10, C#, ModelContextProtocol C# SDK, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-07-apiker-preset-agent-tools-design.md`

## Global Constraints

- Agent-visible read output carries ids and names only - never preset inputs, request paths, bodies or header values.
- One type per file; multi-parameter records chopped one parameter per line; `ToolCatalog` is hand-maintained and every new tool must be added there.
- Every catch logs; write errors as coded results, not exceptions, where the existing tools do.
- Run only the changed test layers: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker` and the `Eling.Backend.Tests` equivalent.
- Always add a `CHANGELOG.md` entry. Do not commit without the user's go-ahead; when committing, take the Eling commit lease first and stage only task-owned files.

## Review Focus

1. A preset whose body holds a secret - the list tool's serialized output must not contain it.
2. Two presets with the same name on one request - `apiker_run` must pick the newest by `CreatedAt`, and an id must always win over a name.
3. `queryOff` marking a preset query name - that name must not reach the run, while an explicit `query` argument with the same name must.
4. An unknown preset on `apiker_run` - a coded `preset_not_found` result, no HTTP call.
5. A preset for a Scratchpad entry - save, list and run must accept the entry id like a module request id.

---

### Task 1: `ApikerPresetInputs.Merge` in `Eling.Core`

**Files:**
- Create: `src/backend/Eling.Core/Apiker/ApikerPresetValues.cs`
- Create: `src/backend/Eling.Core/Apiker/ApikerPresetInputs.cs`
- Test: `tests/Eling.Core.Tests/Apiker/ApikerPresetInputsTests.cs`

**Interfaces:**
- Produces: `public sealed record ApikerPresetValues(IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Variables, string? Body)` and `public static ApikerPresetValues Merge(string inputsJson, IReadOnlyDictionary<string, string>? query, IReadOnlyDictionary<string, string>? variables, string? body)`.

- [ ] **Step 1: Write the failing tests**

```csharp
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerPresetInputsTests
{
    private const string Inputs = """
    { "path": { "id": "7" }, "query": { "page": "2", "off": "x" }, "queryOff": { "off": true },
      "extra": "a=1&b=2", "body": "{\"b\":1}" }
    """;

    [Fact]
    public void Merge_FillsQueryFromPreset_ExtraPairs_SkipsQueryOffNames()
    {
        var merged = ApikerPresetInputs.Merge(Inputs, null, null, null);

        Assert.Equal(new Dictionary<string, string> { ["page"] = "2", ["a"] = "1", ["b"] = "2" }, merged.Query);
    }

    [Fact]
    public void Merge_PresetPathBecomesVariable()
    {
        var merged = ApikerPresetInputs.Merge(Inputs, null, null, null);

        Assert.Equal(new Dictionary<string, string> { ["id"] = "7" }, merged.Variables);
    }

    [Fact]
    public void Merge_ExplicitArgumentsWinFieldByField()
    {
        var merged = ApikerPresetInputs.Merge(Inputs,
            new Dictionary<string, string> { ["page"] = "9", ["off"] = "yes" },
            new Dictionary<string, string> { ["id"] = "8" },
            "{\"b\":2}");

        Assert.Equal("9", merged.Query["page"]);
        Assert.Equal("yes", merged.Query["off"]);
        Assert.Equal("8", merged.Variables["id"]);
        Assert.Equal("{\"b\":2}", merged.Body);
    }

    [Fact]
    public void Merge_EmptyPresetBody_KeepsStoredBody()
    {
        var merged = ApikerPresetInputs.Merge("""{ "body": "" }""", null, null, null);

        Assert.Null(merged.Body);
    }

    [Fact]
    public void Merge_InvalidJson_Throws()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ApikerPresetInputs.Merge("not json", null, null, null));
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerPresetInputsTests`
Expected: FAIL - the type does not exist.

- [ ] **Step 3: Implement the values record and the merge**

`Merge` parses `inputsJson` with `JsonDocument`: `query` entries are skipped when `queryOff[name] == true`, `extra` is split on `&` then `=` (a pair without `=` keeps an empty value), explicit `query` overrides both, `path` goes under explicit `variables`, and `Body` is the explicit body, else the preset body when non-empty, else null.

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS (5 tests).

---

### Task 2: Preset MCP tools and the catalog

**Files:**
- Create: `src/backend/Eling.Backend/Mcp/Tools/ApikerPresetName.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/ApikerPresetResult.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/ApikerPresetsTool.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/ApikerSavePresetTool.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/ApikerDeletePresetTool.cs`
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs`
- Test: `tests/Eling.Backend.Tests/Apiker/ApikerToolsTests.cs`

**Interfaces:**
- Consumes: `JsonApikerStore`, `ApikerPresetsStore`.
- Produces: `ApikerPresetName(string Id, string RequestId, string Name)`; `ApikerPresetResult(bool Ok, string? Error, string? Id, string? Name)`;
  `apiker_presets(requestId?, name?)`, `apiker_save_preset(requestId, name, inputs, presetId?)`,
  `apiker_delete_preset(presetId)`.

- [ ] **Step 1: Write the failing tests**

In `ApikerToolsTests`: update `ToolCatalog_ContainsAllFiveApikerTools_InApikerGroup` to the eight names in alphabetical catalog order (`apiker_delete_preset`, `apiker_import_curl`, `apiker_modules`, `apiker_presets`, `apiker_requests`, `apiker_run`, `apiker_save_preset`, `apiker_specs`), and add:

```csharp
[Fact]
public async Task Presets_ReturnsIdsAndNamesOnly()
{
    var store = Store;
    ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{\"query\":{\"secret\":\"TOP-SECRET\"}}", Stamp);

    var items = await new ApikerPresetsTool(store).PresetsAsync();

    var item = Assert.Single(items);
    Assert.Equal("r1", item.RequestId);
    Assert.Equal("prod", item.Name);
    Assert.DoesNotContain("TOP-SECRET", JsonSerializer.Serialize(item));
}

[Fact]
public async Task SavePreset_CreatesThenUpdatesById()
{
    var store = Store;
    store.Update(current => current with { Requests = [new ApikerRequest("r1", "m1", "getUsers",
        [new ApikerHttpStep("http", "GET", "https://api.example.com/x", [], null)], "manual", null, null, Stamp, Stamp)] });
    var tool = new ApikerSavePresetTool(store);

    var created = await tool.SaveAsync("r1", "prod", "{\"query\":{\"a\":\"1\"}}");
    Assert.True(created.Ok);
    var updated = await tool.SaveAsync("r1", "prod-2", "{\"query\":{\"a\":\"2\"}}", created.Id);

    Assert.True(updated.Ok);
    var preset = Assert.Single(ApikerPresetsStore.All(store.StorageDirectory));
    Assert.Equal("prod-2", preset.Name);
    Assert.Contains("\"a\":\"2\"", preset.Inputs);
}

[Fact]
public async Task SavePreset_UnknownRequest_ReturnsError()
{
    var result = await new ApikerSavePresetTool(Store).SaveAsync("nope", "prod", "{}");

    Assert.False(result.Ok);
    Assert.Contains("request not found", result.Error);
}

[Fact]
public async Task SavePreset_ScratchEntryId_IsAccepted()
{
    var store = Store;
    store.Update(current => current with { ScratchEntries = [new ApikerScratchEntry("s1", "lint", [], [], Stamp, Stamp)] });

    var result = await new ApikerSavePresetTool(store).SaveAsync("s1", "prod", "{}");

    Assert.True(result.Ok);
    Assert.Equal("s1", Assert.Single(ApikerPresetsStore.All(store.StorageDirectory)).RequestId);
}

[Fact]
public async Task DeletePreset_RemovesIt()
{
    var store = Store;
    var preset = Assert.Single(ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{}", Stamp));

    var result = await new ApikerDeletePresetTool(store).DeleteAsync(preset.Id);

    Assert.True(result.Ok);
    Assert.Empty(ApikerPresetsStore.All(store.StorageDirectory));
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~ApikerToolsTests`
Expected: FAIL - the tool types do not exist.

- [ ] **Step 3: Implement the projection, result and three tools**

Follow `ApikerRequestsTool`/`ApikerImportCurlTool`: constructor-injected `JsonApikerStore`, `[McpServerToolType]`, one `[McpServerTool]` method each with `[Description]` on the method and every parameter. `SaveAsync` checks `Requests` by id then `ScratchEntries` by id, rejects a blank name, runs `ApikerPresetsStore.CleanInputs`, updates by `presetId` when given (error `preset not found` when the id is unknown) and adds otherwise. `DeleteAsync` returns the store's boolean as `Ok`/`preset not found`. Add the three entries to `ToolCatalog` in the Apiker group.

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS.

---

### Task 3: `preset` argument on `apiker_run`

**Files:**
- Modify: `src/backend/Eling.Backend/Apiker/ApikerPresetsStore.cs` (add `Find`)
- Create: `src/backend/Eling.Backend/Apiker/ApikerRunPreset.cs`
- Modify: `src/backend/Eling.Backend/Mcp/Tools/ApikerRunTool.cs`
- Test: `tests/Eling.Backend.Tests/Apiker/ApikerToolsTests.cs`

**Interfaces:**
- Consumes: `ApikerPresetInputs.Merge` from Task 1.
- Produces: `public static ApikerPreset? Find(IReadOnlyList<ApikerPreset> presets, string requestId, string key)`; `public sealed record ApikerRunPresetOutcome(ApikerPresetValues? Values, string? ErrorCode, string? Error)` and `public static ApikerRunPresetOutcome Resolve(IReadOnlyList<ApikerPreset> presets, string requestId, string preset, IReadOnlyDictionary<string, string>? query, IReadOnlyDictionary<string, string>? variables, string? body)`; `apiker_run(..., preset?)`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void FindPreset_IdBeatsName_AndNewestNameWins()
{
    var old = new ApikerPreset("p1", "r1", "prod", "{}", Stamp, Stamp);
    var newest = new ApikerPreset("p2", "r1", "prod", "{}", Stamp.AddMinutes(1), Stamp.AddMinutes(1));
    var other = new ApikerPreset("p3", "r2", "prod", "{}", Stamp, Stamp);
    var all = new[] { old, newest, other };

    Assert.Equal("p1", ApikerPresetsStore.Find(all, "r1", "p1")?.Id);
    Assert.Equal("p2", ApikerPresetsStore.Find(all, "r1", "prod")?.Id);
    Assert.Null(ApikerPresetsStore.Find(all, "r1", "missing"));
}

[Fact]
public void ResolveRunPreset_Unknown_ReturnsCodedError()
{
    var outcome = ApikerRunPreset.Resolve([], "r1", "prod", null, null, null);

    Assert.Null(outcome.Values);
    Assert.Equal("preset_not_found", outcome.ErrorCode);
}

[Fact]
public void ResolveRunPreset_MergesInputsAsDefaults()
{
    var preset = new ApikerPreset("p1", "r1", "prod", "{\"query\":{\"page\":\"2\"},\"body\":\"{\\\"x\\\":1}\"}", Stamp, Stamp);

    var outcome = ApikerRunPreset.Resolve([preset], "r1", "prod",
        new Dictionary<string, string> { ["page"] = "9" }, null, null);

    Assert.Null(outcome.ErrorCode);
    Assert.Equal("9", outcome.Values!.Query["page"]);
    Assert.Equal("{\"x\":1}", outcome.Values.Body);
}

[Fact]
public void ResolveRunPreset_UnreadableInputs_ReturnsCodedError()
{
    var preset = new ApikerPreset("p1", "r1", "prod", "not json", Stamp, Stamp);

    var outcome = ApikerRunPreset.Resolve([preset], "r1", "prod", null, null, null);

    Assert.Equal("invalid_preset", outcome.ErrorCode);
}
```

(The second assertion in `ResolveRunPreset_MergesInputsAsDefaults` is the real one: the explicit `page` wins and the preset body is kept.)

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~FindPreset_IdBeatsName|FullyQualifiedName~ResolveRunPreset"`
Expected: FAIL - `Find` and `ApikerRunPreset` do not exist.

- [ ] **Step 3: Implement `Find`, `ApikerRunPreset` and wire the run tool**

`Find` filters by `RequestId`, matches `Id` exactly first, then a case-insensitive name ordered by `CreatedAt` descending. `ApikerRunPreset.Resolve` calls `Find` and returns `preset_not_found` when nothing matches; it returns `invalid_preset` when `Merge` throws `JsonException`; otherwise it returns the merged `ApikerPresetValues`. In `ApikerRunTool.RunAsync` add `[Description("Preset name or id of this request; its inputs fill this call as defaults and explicit arguments win.")] string? preset = null` after `env`; after the request resolves, when `preset` is set, call `Resolve` with `ApikerPresetsStore.All(_jsonApikerStore.StorageDirectory)`, return the coded `ApikerRunResult` on error, and otherwise replace `query`, `variables` and `body` with the merged values (empty maps become null) before the existing `ApikerRequestResolver.Resolve`. Update the `apiker_run` catalog description to mention the preset.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~ApikerToolsTests`
Expected: PASS.

- [ ] **Step 5: Run both Apiker layers**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker`
Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
Expected: all green.

---

### Task 4: CHANGELOG

**Files:**
- Modify: `CHANGELOG.md`

- [ ] **Step 1: Add an `[Unreleased]` entry**

Under `### Added`: `**Apiker preset tools for agents**: \`apiker_presets\` lists preset ids, request ids and names (never inputs), \`apiker_save_preset\` creates or updates one, \`apiker_delete_preset\` removes it, and \`apiker_run\` accepts \`preset\` (id, else the newest preset by name) whose inputs fill query, path variables and body as defaults that explicit arguments override.`

---

### Task 5: Verification and spec Results

**Files:**
- Modify: `docs/superpowers/specs/2026-12-07-apiker-preset-agent-tools-design.md`

- [ ] **Step 1: Confirm the final green runs**

Both Apiker filters from Task 3 Step 5, with the counts noted.

- [ ] **Step 2: Update the spec's Results**

Record the test counts, the final tool list, and any deviation.
