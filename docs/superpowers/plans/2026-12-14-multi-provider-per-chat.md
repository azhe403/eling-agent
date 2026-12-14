# Multi Provider Profiles with Per-Chat Model Selection Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let the desktop configure several OpenAI-compatible provider profiles and remember a provider + model per chat.

**Architecture:** `ProviderStore` becomes a profile store (`agent-provider.json` v2 with `activeProfileId` + `profiles`, migrated from the legacy single-provider document). Legacy `/api/agent/provider` routes keep their shape and operate on the active profile; new `/api/agent/provider/profiles` routes manage each profile. Chat turns carry an optional provider/model: `SendMessageRequest` -> `AgentTurnService` -> `ChatRecord`, and `MeaiChatGateway` resolves the connection for the request's provider. The desktop Settings page manages profiles; the chat header has provider and model pickers restored from the chat record.

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, Avalonia 12 + ReactiveUI, xUnit, System.Text.Json.

**Spec:** docs/superpowers/specs/2026-12-13-multi-provider-per-chat-design.md

## Global Constraints

- `LlmProviderId` is a `readonly record struct` over a ULID: validating constructor (`ArgumentException.ThrowIfNullOrWhiteSpace` + `Ulid.TryParse`), `NewId()`, `Parse`, `TryParse`, null-safe `ToString`. JSON is always the plain lowercase ULID string (type-level `[JsonConverter]`).
- API keys are never returned, logged, or written to chat records. Views expose `hasKey` only.
- Legacy `/api/agent/provider` routes keep their exact request/response shape and operate on the active profile.
- At least one profile remains after a delete; deleting the active profile promotes the first remaining profile in file order.
- Empty or omitted `apiKey` on update keeps the stored key, per profile. `null`/omitted `baseUrl` or `model` leaves the field unchanged.
- Chat selection is per chat (`providerId` + `model` on `ChatRecord`); the active profile is only the default for a new chat and the fallback when a chat's provider is gone.
- Chat files stay readable by an older build: new properties are optional and default to null.
- Multi-parameter records are declared one parameter per line; never use tuples.
- Every catch block logs.
- Desktop types that notify changes derive from `ReactiveObject`.
- Persisted JSON uses `JsonDefaults.Shared` (camelCase, indented).
- Run only the lite tests that touch the changed files; the full suite runs when the user asks.
- Every commit happens under a green commit lease (`commit_lease` before `git add`, refreshed before `git commit`, `commit_release` after).

## Review Focus

1. Deleting the active provider while chats reference it - the chat falls back to the new active profile and the picker never shows the deleted provider.
2. Two chats sending against different providers - each turn uses its own chat's provider, never a shared global one.
3. A legacy or empty provider file (`{}`, missing fields) - load must not crash, and a legacy PUT must still configure a `Default` profile.
4. Empty `apiKey` on a profile update - the key is kept for that profile, never cleared, and never leaks into a response.
5. Duplicate profile names or malformed ids on routes - 400/404 with a message, never a 500.

---

### Task 1: Typed provider id

**Files:**
- Create: `src/backend/Eling.Backend/Agent/Services/LlmProviderId.cs`
- Create: `src/backend/Eling.Backend/Converters/LlmProviderIdJsonConverter.cs`
- Test: `tests/Eling.Backend.Tests/LlmProviderIdTests.cs`

**Interfaces:**
- Produces: `LlmProviderId` (`readonly record struct`, namespace `Eling.Backend.Agent.Services`) with `string Value { get; }`, `LlmProviderId(string value)`, `static LlmProviderId NewId()`, `static LlmProviderId Parse(string value)`, `static bool TryParse(string? value, out LlmProviderId result)`, `override string ToString()`; `LlmProviderIdJsonConverter : JsonConverter<LlmProviderId>`.

- [ ] **Step 1: Write the failing tests**

```csharp
using System.Text.Json;
using Eling.Backend.Agent.Services;
using Eling.Core.Serialization;

namespace Eling.Backend.Tests;

public class LlmProviderIdTests
{
    [Fact]
    public void NewId_RoundTripsThroughJson_AsAPlainString()
    {
        var id = LlmProviderId.NewId();
        var json = JsonSerializer.Serialize(id, JsonDefaults.Shared);
        Assert.Equal($"\"{id.Value}\"", json);
        Assert.Equal(id, JsonSerializer.Deserialize<LlmProviderId>(json, JsonDefaults.Shared));
    }

    [Fact]
    public void Constructor_RejectsANonUlid() =>
        Assert.Throws<ArgumentException>(() => new LlmProviderId("not-a-ulid"));

    [Fact]
    public void TryParse_RejectsNull() => Assert.False(LlmProviderId.TryParse(null, out _));

    [Fact]
    public void DefaultValue_ToStringIsEmpty_NotNull() =>
        Assert.Equal(string.Empty, default(LlmProviderId).ToString());
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~LlmProviderIdTests"`
Expected: build failure - `LlmProviderId` does not exist.

- [ ] **Step 3: Implement the id and its converter**

Mirror `Eling.Core/Memory/MemoryId.cs` exactly (same validation, `NewId`, `Parse`, `TryParse`), except `ToString` returns `Value ?? string.Empty` (like `SkillId`). Put `[JsonConverter(typeof(LlmProviderIdJsonConverter))]` on the struct. `LlmProviderIdJsonConverter` mirrors `Converters/MemoryIdJsonConverter.cs`: `Read` throws `JsonException` when the string is null or `TryParse` fails, `Write` writes `value.ToString()`.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~LlmProviderIdTests"`
Expected: 4 passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/backend/Eling.Backend/Agent/Services/LlmProviderId.cs src/backend/Eling.Backend/Converters/LlmProviderIdJsonConverter.cs tests/Eling.Backend.Tests/LlmProviderIdTests.cs`
`git commit -m "feat(backend): add LlmProviderId value object"`

---

### Task 2: Provider profiles and migration in the store

**Files:**
- Create: `src/backend/Eling.Backend/Agent/Services/ProviderProfile.cs`
- Modify: `src/backend/Eling.Backend/Agent/Services/ProviderStore.cs`
- Test: `tests/Eling.Backend.Tests/ProviderStoreTests.cs`

**Interfaces:**
- Consumes: `LlmProviderId` (Task 1).
- Produces (all on `ProviderStore` unless noted):
  - `ProviderProfile` class: `LlmProviderId Id`, `string Name`, `string? BaseUrl`, `string? Model`, `string? ApiKey`, `List<string> ModelsCached`.
  - `LlmProviderId? ActiveProfileId { get; }`, `bool Exists(LlmProviderId id)`, `IReadOnlyList<ProviderProfile> List()` (snapshot copies).
  - `ProviderView GetActiveView()`, `ProviderView? GetView(LlmProviderId id)`.
  - `ProviderProfile Create(string name, string baseUrl, string? model, string? apiKey, bool activate)`.
  - `ProviderProfile Update(LlmProviderId id, string? name, string? baseUrl, string? model, string? apiKey)`.
  - `bool Delete(LlmProviderId id)` (false = unknown; throws `InvalidOperationException` for the last profile).
  - `void SetActive(LlmProviderId id)`.
  - `bool TryGetConfig(LlmProviderId? id, out string baseUrl, out string? model, out string? apiKey)` - unknown/null id falls back to the active profile.
  - `void SetModelsCached(LlmProviderId id, IReadOnlyList<string> models)`.
  - Legacy, unchanged signatures: `ProviderView GetView()`, `void Update(string? baseUrl, string? model, string? apiKey)`, `bool TryGetConfig(out string baseUrl, out string? model, out string? apiKey)`.
  - Errors: `ArgumentException` for a duplicate/blank name, `KeyNotFoundException` for an unknown id on update/activate.

- [ ] **Step 1: Write the failing tests**

```csharp
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public class ProviderStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"provider-store-{Guid.NewGuid():N}");

    public ProviderStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ProviderStore NewStore() => new(_dir, NullLogger<ProviderStore>.Instance);

    [Fact]
    public void LegacyDocument_MigratesToOneDefaultProfile_AndBacksTheFileUp()
    {
        File.WriteAllText(Path.Combine(_dir, "agent-provider.json"),
            """{"baseUrl":"http://127.0.0.1:11434/v1","model":"qwen3","apiKey":"k","modelsCached":["qwen3"]}""");

        var store = NewStore();

        var view = store.GetActiveView();
        Assert.Equal("http://127.0.0.1:11434/v1", view.BaseUrl);
        Assert.Equal("qwen3", view.Model);
        Assert.True(view.HasKey);
        Assert.Single(store.List());
        Assert.Equal("Default", store.List()[0].Name);
        Assert.True(File.Exists(Path.Combine(_dir, "agent-provider.json.bak")));
        Assert.Contains("\"profiles\"", File.ReadAllText(Path.Combine(_dir, "agent-provider.json")));
    }

    [Fact]
    public void EmptyFile_LeavesTheStoreEmpty_AndLegacyUpdateCreatesADefaultProfile()
    {
        File.WriteAllText(Path.Combine(_dir, "agent-provider.json"), "{}");
        var store = NewStore();
        Assert.Empty(store.List());
        Assert.Null(store.ActiveProfileId);

        store.Update("http://x/v1", "m", "k");

        var only = Assert.Single(store.List());
        Assert.Equal("Default", only.Name);
        Assert.Equal(only.Id, store.ActiveProfileId);
        Assert.True(store.TryGetConfig(out var baseUrl, out _, out _));
        Assert.Equal("http://x/v1", baseUrl);
    }

    [Fact]
    public void Create_RejectsDuplicateNames_CaseInsensitively()
    {
        var store = NewStore();
        store.Create("Work", "http://a", null, null, activate: true);

        Assert.Throws<ArgumentException>(() => store.Create("work", "http://b", null, null, activate: false));
    }

    [Fact]
    public void Delete_ActiveProfile_PromotesTheFirstRemaining_AndTheLastCannotBeDeleted()
    {
        var store = NewStore();
        var a = store.Create("A", "http://a", null, null, activate: true);
        var b = store.Create("B", "http://b", null, null, activate: false);

        Assert.True(store.Delete(a.Id));
        Assert.Equal(b.Id, store.ActiveProfileId);
        Assert.Throws<InvalidOperationException>(() => store.Delete(b.Id));
        Assert.False(store.Delete(LlmProviderId.NewId()));
    }

    [Fact]
    public void Update_EmptyApiKey_KeepsThatProfilesKey_Only()
    {
        var store = NewStore();
        var a = store.Create("A", "http://a", "m", "key-a", activate: true);
        var b = store.Create("B", "http://b", "m", "key-b", activate: false);

        store.Update(b.Id, null, null, null, "");
        store.Update(a.Id, null, null, null, "");

        Assert.True(store.GetView(a.Id)!.HasKey);
        Assert.True(store.GetView(b.Id)!.HasKey);
        var file = File.ReadAllText(Path.Combine(_dir, "agent-provider.json"));
        Assert.Contains("key-a", file);
        Assert.Contains("key-b", file);
    }

    [Fact]
    public void TryGetConfig_UnknownId_FallsBackToTheActiveProfile()
    {
        var store = NewStore();
        store.Create("A", "http://a", "ma", null, activate: true);
        var b = store.Create("B", "http://b", "mb", null, activate: false);

        Assert.True(store.TryGetConfig(LlmProviderId.NewId(), out var fallbackUrl, out var fallbackModel, out _));
        Assert.Equal("http://a", fallbackUrl);
        Assert.Equal("ma", fallbackModel);

        Assert.True(store.TryGetConfig(b.Id, out var bUrl, out var bModel, out _));
        Assert.Equal("http://b", bUrl);
        Assert.Equal("mb", bModel);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ProviderStoreTests"`
Expected: build failure - the profile API does not exist.

- [ ] **Step 3: Implement the profile store**

Keep the existing `_filePath`, `_logger`, `_gate`, `Load`/`Save`/`StoreMigration` structure. Replace the four fields with `List<ProviderProfile> _profiles = []` and `LlmProviderId? _activeProfileId`. Persist a v2 document `{ version: 2, activeProfileId, profiles }`; `Load` first tries that shape, otherwise parses the legacy document and, when any legacy field is set, copies the file to `agent-provider.json.bak` (only when the backup does not exist), builds one profile named `Default`, activates it, and saves. Repair on load: a profile with an empty id gets `NewId()`; an active id that is not in the list becomes the first profile's id. Legacy `Update` creates the `Default` profile when the list is empty. `TryGetConfig(null-or-unknown)` uses the active profile. Keep `ProviderDocument` (legacy) and add `ProfilesDocument`.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ProviderStoreTests"`
Expected: 6 passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/backend/Eling.Backend/Agent/Services/ProviderProfile.cs src/backend/Eling.Backend/Agent/Services/ProviderStore.cs tests/Eling.Backend.Tests/ProviderStoreTests.cs`
`git commit -m "feat(backend): store multiple provider profiles"`

---

### Task 3: Provider profile HTTP routes

**Files:**
- Modify: `src/backend/Eling.Backend/Dtos/ProviderDtos.cs`
- Modify: `src/backend/Eling.Backend/Endpoints/AgentEndpoints.cs`
- Test: `tests/Eling.Backend.Tests/AgentProviderTests.cs`

**Interfaces:**
- Consumes: the profile API from Task 2.
- Produces:
  - `ProviderProfileView(string Id, string Name, string? BaseUrl, string? Model, bool HasKey, List<string> ModelsCached, bool IsActive)`.
  - `CreateProviderProfileRequest(string? Name, string? BaseUrl, string? Model, string? ApiKey, bool Activate)`.
  - `UpdateProviderProfileRequest(string? Name, string? BaseUrl, string? Model, string? ApiKey)`.
  - Routes: `GET/POST /api/agent/provider/profiles`, `PUT/DELETE /api/agent/provider/profiles/{id}`, `POST /api/agent/provider/profiles/{id}/activate`, `POST /api/agent/provider/profiles/{id}/models`, `POST /api/agent/provider/profiles/{id}/test`.

- [ ] **Step 1: Write the failing HTTP tests**

Add `using System.Net;` to the imports and append to `AgentProviderTests` (it already boots the app and has `StartStubProviderAsync`):

```csharp
[Fact]
public async Task Profiles_Crud_KeepsKeysSecret()
{
    var client = _client!;
    var name = UniqueName("Work");
    var create = await client.PostAsJsonAsync("/api/agent/provider/profiles", new
    {
        name,
        baseUrl = "http://127.0.0.1:11434/v1",
        apiKey = "secret-profile"
    });
    create.EnsureSuccessStatusCode();
    var created = await create.Content.ReadAsStringAsync();
    Assert.DoesNotContain("secret-profile", created);
    var id = ExtractId(created);

    var listBody = await client.GetStringAsync("/api/agent/provider/profiles");
    Assert.Contains(name, listBody);
    Assert.DoesNotContain("secret-profile", listBody);

    var update = await client.PutAsJsonAsync($"/api/agent/provider/profiles/{id}", new { name = name + "-2" });
    update.EnsureSuccessStatusCode();
    Assert.Contains(name + "-2", await client.GetStringAsync("/api/agent/provider/profiles"));

    (await client.DeleteAsync($"/api/agent/provider/profiles/{id}")).EnsureSuccessStatusCode();
    Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/agent/provider/profiles/{id}")).StatusCode);
}

[Fact]
public async Task LegacyRoutes_FollowTheActiveProfile()
{
    var client = _client!;
    await CreateProfileAsync(client, UniqueName("A"), "http://a/v1", activate: true);
    var b = await CreateProfileAsync(client, UniqueName("B"), "http://b/v1");

    (await client.PutAsJsonAsync("/api/agent/provider/", new { baseUrl = "http://legacy/v1" })).EnsureSuccessStatusCode();
    Assert.Contains("http://legacy/v1", await client.GetStringAsync("/api/agent/provider/"));

    (await client.PostAsync($"/api/agent/provider/profiles/{b}/activate", null)).EnsureSuccessStatusCode();
    Assert.Contains("http://b/v1", await client.GetStringAsync("/api/agent/provider/"));
}

[Fact]
public async Task ProfileModels_AndTest_UseThatProfilesEndpoint()
{
    var client = _client!;
    var stubPort = await StartStubProviderAsync();
    var id = await CreateProfileAsync(client, UniqueName("Stub"), $"http://127.0.0.1:{stubPort}");

    var models = await client.PostAsync($"/api/agent/provider/profiles/{id}/models", null);
    models.EnsureSuccessStatusCode();
    Assert.Contains("m1", await models.Content.ReadAsStringAsync());

    var test = await client.PostAsJsonAsync($"/api/agent/provider/profiles/{id}/test", new { });
    test.EnsureSuccessStatusCode();
    Assert.Contains("\"ok\":true", await test.Content.ReadAsStringAsync());
}

[Fact]
public async Task UnknownProfile_Returns404_AndDuplicateName400()
{
    var client = _client!;
    Assert.Equal(HttpStatusCode.NotFound,
        (await client.PutAsJsonAsync($"/api/agent/provider/profiles/{LlmProviderId.NewId()}", new { name = "ghost" })).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,
        (await client.PutAsJsonAsync("/api/agent/provider/profiles/not-an-id", new { name = "x" })).StatusCode);

    var name = UniqueName("Dup");
    await CreateProfileAsync(client, name, "http://a/v1");
    var dup = await client.PostAsJsonAsync("/api/agent/provider/profiles", new { name = name.ToLowerInvariant(), baseUrl = "http://b/v1" });
    Assert.Equal(HttpStatusCode.BadRequest, dup.StatusCode);
}
```

Helpers in the test class (names must be unique because the app data dir is shared across the collection):

```csharp
private static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";

private static string ExtractId(string body) =>
    System.Text.RegularExpressions.Regex.Match(body, "\"id\":\"([0-9a-z]{26})\"").Groups[1].Value;

private static async Task<string> CreateProfileAsync(HttpClient client, string name, string baseUrl, bool activate = false)
{
    var response = await client.PostAsJsonAsync("/api/agent/provider/profiles", new { name, baseUrl, activate });
    response.EnsureSuccessStatusCode();
    return ExtractId(await response.Content.ReadAsStringAsync());
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderTests"`
Expected: the new tests fail with 404 on `/profiles`.

- [ ] **Step 3: Implement the routes and DTOs**

Add the three DTOs to `ProviderDtos.cs` (one parameter per line). In `AgentEndpoints.cs` add a private `ToView(ProviderProfile, ProviderStore)` helper and the seven profile routes. Parse ids with `LlmProviderId.TryParse` (400 on failure). Map `KeyNotFoundException` -> 404, `ArgumentException`/`InvalidOperationException` -> 400. Rewire the legacy `models` route to `store.ActiveProfileId` + `store.SetModelsCached(id, models)`, and keep legacy `GET/PUT/test` on the store's legacy methods.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderTests"`
Expected: all passed (the four existing tests plus the four new ones).

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/backend/Eling.Backend/Dtos/ProviderDtos.cs src/backend/Eling.Backend/Endpoints/AgentEndpoints.cs tests/Eling.Backend.Tests/AgentProviderTests.cs`
`git commit -m "feat(backend): expose provider profile routes"`

---

### Task 4: Chat selection persisted on the chat record

**Files:**
- Modify: `src/backend/Eling.Backend/Agent/Services/ChatRecord.cs`
- Modify: `src/backend/Eling.Backend/Agent/Services/BackendChatStore.cs`
- Modify: `src/backend/Eling.Backend/Dtos/ChatDtos.cs`
- Modify: `src/backend/Eling.Backend/Agent/Services/AgentTurnService.cs` (overloads persist the selection only)
- Modify: `src/backend/Eling.Backend/Endpoints/AgentChatEndpoints.cs`
- Test: `tests/Eling.Backend.Tests/AgentProviderSelectionTests.cs` (create)

**Interfaces:**
- Consumes: `LlmProviderId` (Task 1), `ProviderStore.Exists` (Task 2).
- Produces:
  - `ChatRecord`: `LlmProviderId? ProviderId { get; set; }`, `string? Model { get; set; }`.
  - `ChatSelectionDto(string? ProviderId, string? Model)` in `ChatDtos.cs`.
  - `SendMessageRequest(string Workspace, string Message, string? ChatId, LlmProviderId? ProviderId = null, string? Model = null)`.
  - `BackendChatStore`: `ChatSelectionDto? GetSelection(string id)`, `ChatSelectionDto? SetSelection(string id, LlmProviderId? providerId, string? model)`, `void ApplySelection(ChatRecord chat, LlmProviderId? providerId, string? model)` (merge, save).
  - `AgentTurnService.SendAsync(string workspace, string? chatId, string message, LlmProviderId? providerId, string? model, CancellationToken ct)` and `RunTurnAsync(string workspace, string? chatId, string message, LlmProviderId? providerId, string? model, CancellationToken ct, Func<TurnStreamEvent, Task>? onEvent)`; the old overloads stay and delegate with `null, null`. This task only persists the selection; resolution stays on the active profile.
  - Routes: `GET /api/agent/chats/{id}/selection`, `PUT /api/agent/chats/{id}/selection` (full replace; non-null unknown provider -> 400; unknown chat -> 404).

- [ ] **Step 1: Write the failing tests**

Create `AgentProviderSelectionTests` with the same fixture shape as `AgentProviderTests` (app + `_client` in `InitializeAsync`, `[Collection(ElingDataDirCollection.Name)]`), plus a temp `_workspace` attached through `POST /api/agent/workspaces/`, and stubs modeled on `AgentChatTests.StartStubAsync` (map `POST /chat/completions`). Helpers: `StubUrlAsync(string label)` returns the stub base URL and answers with `"{label}:{model}"` (it reads `model` from the request body), `CreateProfileAsync(string name, string baseUrl, bool activate = false, string? model = null)` returns the profile id, `CreateChatAsync(string? providerId = null, string? model = null)` posts a message and returns the chat id.

```csharp
[Fact]
public void ChatRecord_SerializesProviderIdAsAPlainString()
{
    var id = LlmProviderId.NewId();
    var json = JsonSerializer.Serialize(new ChatRecord { Id = "c1", ProviderId = id, Model = "m1" }, JsonDefaults.Shared);
    Assert.Contains($"\"providerId\":\"{id.Value}\"", json);
    Assert.Equal(id, JsonSerializer.Deserialize<ChatRecord>(json, JsonDefaults.Shared)!.ProviderId);
}

[Fact]
public async Task Send_WithProviderAndModel_PersistsTheSelectionOnTheChat()
{
    var providerId = await CreateProfileAsync("P", await StubUrlAsync("hi"), activate: true);
    var chatId = await CreateChatAsync(providerId, "m-selected");

    var body = await _client!.GetStringAsync($"/api/agent/chats/{chatId}/selection");
    Assert.Contains(providerId, body);
    Assert.Contains("m-selected", body);
}

[Fact]
public async Task SelectionPut_ReplacesBothFields_AndRejectsAnUnknownProvider()
{
    var providerId = await CreateProfileAsync("P", await StubUrlAsync("hi"), activate: true);
    var chatId = await CreateChatAsync();

    (await _client!.PutAsJsonAsync($"/api/agent/chats/{chatId}/selection", new { providerId, model = "m1" })).EnsureSuccessStatusCode();
    (await _client.PutAsJsonAsync($"/api/agent/chats/{chatId}/selection", new { providerId = (string?)null, model = (string?)null })).EnsureSuccessStatusCode();

    var cleared = await _client.GetStringAsync($"/api/agent/chats/{chatId}/selection");
    Assert.DoesNotContain("m1", cleared);

    var bad = await _client.PutAsJsonAsync($"/api/agent/chats/{chatId}/selection", new { providerId = LlmProviderId.NewId().Value, model = "m1" });
    Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderSelectionTests"`
Expected: build failure - `ChatRecord.ProviderId` and the selection route do not exist.

- [ ] **Step 3: Implement the record, store, DTO, turn overloads and routes**

- `ChatRecord`: add the two properties.
- `BackendChatStore`: implement the three methods with the existing `_gate`/`Load`/`Save`.
- `ChatDtos`: extend `SendMessageRequest` (one parameter per line) and add `ChatSelectionDto`.
- `AgentTurnService`: add the overloads; after `GetOrCreate`, when a selection arrived call `chats.ApplySelection(chat, providerId, model)`. Keep `ResolveModel()` on the active profile for now.
- `AgentChatEndpoints`: add the two selection routes; inject `ProviderStore` into the PUT for the existence check; pass `req.ProviderId`/`req.Model` to the new turn overloads on all three chat routes.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderSelectionTests|FullyQualifiedName~AgentChatTests"`
Expected: all passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/backend/Eling.Backend/Agent/Services/ChatRecord.cs src/backend/Eling.Backend/Agent/Services/BackendChatStore.cs src/backend/Eling.Backend/Dtos/ChatDtos.cs src/backend/Eling.Backend/Agent/Services/AgentTurnService.cs src/backend/Eling.Backend/Endpoints/AgentChatEndpoints.cs tests/Eling.Backend.Tests/AgentProviderSelectionTests.cs`
`git commit -m "feat(backend): persist a provider selection per chat"`

---

### Task 5: Turn resolution across providers

**Files:**
- Modify: `src/backend/Eling.Backend/Agent/Ports/AgentMessages.cs`
- Modify: `src/backend/Eling.Backend/Agent/Services/AgentTurnService.cs`
- Modify: `src/backend/Eling.Backend/Agent/Infrastructure/Ai/MeaiChatGateway.cs`
- Test: `tests/Eling.Backend.Tests/AgentProviderSelectionTests.cs`

**Interfaces:**
- Consumes: `ChatRecord.ProviderId/Model` (Task 4), `ProviderStore.TryGetConfig(LlmProviderId?, ...)` (Task 2).
- Produces: `SingleShotRequest(string Model, IReadOnlyList<AgentMessage> Messages, IReadOnlyList<ToolDefinition> Tools, string? SessionId = null, LlmProviderId? ProviderId = null)`; `AgentTurnService.ResolveModel(ChatRecord chat)`.

- [ ] **Step 1: Write the failing tests**

Append to `AgentProviderSelectionTests`:

```csharp
[Fact]
public async Task Turn_UsesTheChatsProviderAndModel_NotTheActiveOne()
{
    await CreateProfileAsync("A", await StubUrlAsync("from-a"), activate: true, model: "ma");
    var b = await CreateProfileAsync("B", await StubUrlAsync("from-b"), model: "mb");

    var send = await _client!.PostAsJsonAsync("/api/agent/chats", new { workspace = _workspace, message = "hello", providerId = b, model = "m-b" });
    send.EnsureSuccessStatusCode();
    Assert.Contains("from-b:m-b", await send.Content.ReadAsStringAsync());
}

[Fact]
public async Task Turn_FallsBackToTheActiveProfile_WhenTheChatsProviderIsGone()
{
    await CreateProfileAsync("A", await StubUrlAsync("from-a"), activate: true, model: "ma");
    var b = await CreateProfileAsync("B", await StubUrlAsync("from-b"), model: "mb");
    var chatId = await CreateChatAsync(b, "m-b");

    (await _client!.DeleteAsync($"/api/agent/provider/profiles/{b}")).EnsureSuccessStatusCode();
    var again = await _client.PostAsJsonAsync($"/api/agent/chats/{chatId}/messages", new { workspace = _workspace, message = "again" });
    again.EnsureSuccessStatusCode();
    Assert.Contains("from-a:ma", await again.Content.ReadAsStringAsync());
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderSelectionTests"`
Expected: both fail - the turn always uses the active provider (`from-a:ma` in the first test).

- [ ] **Step 3: Implement the resolution**

- `AgentMessages.cs`: add `LlmProviderId? ProviderId = null` to `SingleShotRequest`.
- `MeaiChatGateway`: replace `store.TryGetConfig(out var baseUrl, out _, out var apiKey)` with `store.TryGetConfig(request.ProviderId, out var baseUrl, out _, out var apiKey)` in both `CompleteAsync` and `CompleteStreamingAsync`.
- `AgentTurnService`: replace `ResolveModel()` with `ResolveModel(ChatRecord chat)`: the chat's `Model` when the chat's provider exists and the model is non-empty; else `provider.TryGetConfig(chat.ProviderId, out _, out var profileModel, out _)`'s model when non-empty; else `"default"`. Build the request with `ProviderId: chat.ProviderId`.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderSelectionTests|FullyQualifiedName~MeaiChatGatewayStreamTests"`
Expected: all passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/backend/Eling.Backend/Agent/Ports/AgentMessages.cs src/backend/Eling.Backend/Agent/Services/AgentTurnService.cs src/backend/Eling.Backend/Agent/Infrastructure/Ai/MeaiChatGateway.cs tests/Eling.Backend.Tests/AgentProviderSelectionTests.cs`
`git commit -m "feat(backend): resolve the turn provider per chat"`

---

### Task 6: Desktop API client surface

**Files:**
- Modify: `src/desktop/Eling.Desktop/Models/AgentDtos.cs`
- Modify: `src/desktop/Eling.Desktop/Models/AgentChatDtos.cs`
- Modify: `src/desktop/Eling.Desktop/Services/ElingApiClient.cs`
- Test: `tests/Eling.Desktop.Tests/AgentApiTests.cs`

**Interfaces:**
- Consumes: the routes from Tasks 3 and 4.
- Produces:
  - `ProviderProfileDto(string Id, string Name, string? BaseUrl, string? Model, bool HasKey, List<string> ModelsCached, bool IsActive)`.
  - `ChatSelectionDto(string? ProviderId, string? Model)`.
  - `ElingApiClient`: `GetProviderProfilesAsync`, `CreateProviderProfileAsync(string name, string baseUrl, string? model, string? apiKey, bool activate)`, `UpdateProviderProfileAsync(string id, string? name, string? baseUrl, string? model, string? apiKey)`, `DeleteProviderProfileAsync(string id)`, `ActivateProviderProfileAsync(string id)`, `FetchModelsAsync(string id)`, `TestProviderAsync(string id, string? baseUrl, string? model, string? apiKey)`, `GetChatSelectionAsync(string chatId)`, `SaveChatSelectionAsync(string chatId, string? providerId, string? model)`.
  - New send overloads `SendMessageAsync(..., string? providerId, string? model, ...)` and `SendStreamingAsync(..., string? providerId, string? model, Action<ChatStreamEvent>, ...)`; the old ones delegate with nulls.

- [ ] **Step 1: Write the failing tests**

Append to `AgentApiTests`:

```csharp
[Fact]
public async Task ProfileRoutes_HitTheProfileScopedPaths()
{
    var hits = new List<string>();
    var handler = new StubHandler(request =>
    {
        hits.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        var body = request.RequestUri!.AbsolutePath.EndsWith("/profiles")
            ? """{"code":"ok","message":"ok","data":[{"id":"p1","name":"P","baseUrl":"http://p","model":null,"hasKey":true,"modelsCached":[],"isActive":true}]}"""
            : """{"code":"ok","message":"ok","data":[]}""";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
    });
    var client = CreateClient(handler);

    await client.GetProviderProfilesAsync();
    await client.FetchModelsAsync("p1");
    await client.TestProviderAsync("p1", "http://typed", "m1", null);
    await client.ActivateProviderProfileAsync("p1");
    await client.DeleteProviderProfileAsync("p1");

    Assert.Contains("GET /api/agent/provider/profiles", hits);
    Assert.Contains("POST /api/agent/provider/profiles/p1/models", hits);
    Assert.Contains("POST /api/agent/provider/profiles/p1/test", hits);
    Assert.Contains("POST /api/agent/provider/profiles/p1/activate", hits);
    Assert.Contains("DELETE /api/agent/provider/profiles/p1", hits);
}

[Fact]
public async Task ChatSelection_RoundTrips()
{
    var bodies = new List<string>();
    var handler = new StubHandler(request =>
    {
        if (request.Method == HttpMethod.Put)
        {
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":"ok","message":"ok","data":{"providerId":"p1","model":"m1"}}""")
        };
    });
    var client = CreateClient(handler);

    var selection = await client.GetChatSelectionAsync("c1");
    Assert.Equal("p1", selection!.ProviderId);
    await client.SaveChatSelectionAsync("c1", "p1", "m1");
    Assert.Contains("\"providerId\":\"p1\"", bodies.Single());
}

[Fact]
public async Task SendStreaming_IncludesProviderAndModel()
{
    string? body = null;
    var handler = new StubHandler(request =>
    {
        body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("", Encoding.UTF8, "text/event-stream") };
    });
    var client = CreateClient(handler);

    await client.SendStreamingAsync("C:\\work", "hi", null, "p1", "m1", _ => { });

    Assert.Contains("\"providerId\":\"p1\"", body);
    Assert.Contains("\"model\":\"m1\"", body);
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~AgentApiTests"`
Expected: build failure - the new members do not exist.

- [ ] **Step 3: Implement the DTOs and client methods**

Add the records (one parameter per line). Implement each method like the existing provider methods: `GetClient()`, the exact route above, `ReadEnvelopeAsync<T>` on success, `WarnOnFailureAsync` otherwise, and a logged catch returning the empty/null value. The new send overloads build `new { workspace, message, chatId, providerId, model }`.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~AgentApiTests"`
Expected: all passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/desktop/Eling.Desktop/Models/AgentDtos.cs src/desktop/Eling.Desktop/Models/AgentChatDtos.cs src/desktop/Eling.Desktop/Services/ElingApiClient.cs tests/Eling.Desktop.Tests/AgentApiTests.cs`
`git commit -m "feat(desktop): add provider profile API client"`

---

### Task 7: Settings provider manager

**Files:**
- Modify: `src/desktop/Eling.Desktop/ViewModels/SettingsViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/SettingsView.axaml`
- Test: `tests/Eling.Desktop.Tests/SettingsProviderTests.cs`

**Interfaces:**
- Consumes: `ProviderProfileDto`, `ElingApiClient` profile methods (Task 6).
- Produces on `SettingsViewModel`:
  - `ObservableCollection<ProviderProfileDto> Providers`, `ProviderProfileDto? SelectedProvider`, `ObservableCollection<string> Models`.
  - Form: `ProfileName`, `ProviderBaseUrl`, `ApiKey`, `SelectedModel`, `StatusText`, `IsBusy`.
  - Read-only: `bool HasProviders`, `bool CanDeleteProvider` (`Providers.Count > 1`), `string ActiveProviderName`, `bool IsDeletePromptOpen`, `string DeletePromptText`.
  - Commands: `LoadCommand`, `NewProviderCommand`, `DeleteProviderCommand`, `ConfirmDeleteProviderCommand`, `CancelDeleteProviderCommand`, `ActivateProviderCommand`, `FetchModelsCommand`, `TestCommand`, `SaveCommand` (log-format command stays).

- [ ] **Step 1: Write the failing tests**

New file `tests/Eling.Desktop.Tests/SettingsProviderTests.cs`, copying the `[Collection(UserScopeCollection.Name)]` + temp `ELING_USER_SCOPE` fixture from `SettingsViewModelTests`, with a stub handler that serves `/api/agent/provider/profiles` (two profiles: `p1` "Alpha" active, `p2` "Beta"), echoes mutations, and records `LastRequest` (`METHOD path body`):

```csharp
[Fact]
public async Task Load_SelectsTheActiveProfile()
{
    var vm = CreateViewModel(new StubHandler());
    await vm.LoadAsync();
    Assert.Equal("p1", vm.SelectedProvider!.Id);
    Assert.Equal("Alpha", vm.ProfileName);
    Assert.True(vm.HasProviders);
    Assert.True(vm.CanDeleteProvider);
}

[Fact]
public async Task Save_UpdatesTheSelectedProfile()
{
    var handler = new StubHandler();
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    vm.ProfileName = "Alpha 2";
    await vm.SaveCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("PUT /api/agent/provider/profiles/p1", handler.Requests);
    Assert.Contains("\"name\":\"Alpha 2\"", handler.LastBody);
}

[Fact]
public async Task NewProvider_CreatesAProfile()
{
    var handler = new StubHandler();
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    await vm.NewProviderCommand.Execute().FirstAsync().ToTask();
    Assert.Null(vm.SelectedProvider);
    vm.ProfileName = "Gamma";
    vm.ProviderBaseUrl = "http://g/v1";
    await vm.SaveCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("POST /api/agent/provider/profiles", handler.Requests);
    Assert.Contains("\"name\":\"Gamma\"", handler.LastBody);
}

[Fact]
public async Task Delete_IsUnavailable_ForTheLastProfile()
{
    var handler = new StubHandler(singleProfile: true);
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    Assert.False(vm.CanDeleteProvider);
}

[Fact]
public async Task Activate_PostsTheActivateRoute()
{
    var handler = new StubHandler();
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    await vm.ActivateProviderCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("POST /api/agent/provider/profiles/p1/activate", handler.Requests);
}

[Fact]
public async Task FetchModels_UsesTheProfileRoute()
{
    var handler = new StubHandler();
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    await vm.FetchModelsCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("POST /api/agent/provider/profiles/p1/models", handler.Requests);
}

[Fact]
public async Task Test_ProbesTheFormValues()
{
    var handler = new StubHandler();
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    vm.ProviderBaseUrl = "http://typed/v1";
    vm.SelectedModel = "typed-model";
    await vm.TestCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("POST /api/agent/provider/profiles/p1/test", handler.Requests);
    Assert.Contains("http://typed/v1", handler.LastBody);
    Assert.Contains("typed-model", handler.LastBody);
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~SettingsProviderTests"`
Expected: build failure - the members do not exist.

- [ ] **Step 3: Implement the ViewModel and view**

- `SelectedProvider` setter fills the form (empty `ApiKey`) and the `Models` list (cached models plus the profile's model).
- `LoadAsync` fetches the profiles, selects the active one, and keeps the backend URL / close-to-tray / log-format loading.
- `SaveAsync` creates when nothing is selected, otherwise updates the selected id with the form values; reloads the list afterwards.
- `DeleteProviderCommand` opens the inline prompt (`DeletePromptText = $"Delete provider {name}?"`); confirm calls `DeleteProviderProfileAsync` and reloads; cancel closes it.
- `FetchModelsAsync` requires a selected profile (status line says to save first otherwise).
- `TestAsync` calls `TestProviderAsync(SelectedProvider.Id, ProviderBaseUrl, SelectedModel, ApiKey)`.
- `SettingsView.axaml`: replace the single Provider card with the profile ComboBox + New/Delete/Set active buttons, the form fields, and the inline delete prompt. Keep the existing dark card style and the log/backend cards.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~SettingsProviderTests|FullyQualifiedName~SettingsViewModelTests"`
Expected: all passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/desktop/Eling.Desktop/ViewModels/SettingsViewModel.cs src/desktop/Eling.Desktop/Views/SettingsView.axaml tests/Eling.Desktop.Tests/SettingsProviderTests.cs`
`git commit -m "feat(desktop): manage provider profiles in settings"`

---

### Task 8: Chat provider and model pickers per chat

**Files:**
- Modify: `src/desktop/Eling.Desktop/ViewModels/ChatViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/ChatView.axaml`
- Test: `tests/Eling.Desktop.Tests/ChatProviderSelectionTests.cs`

**Interfaces:**
- Consumes: `ProviderProfileDto`, `ChatSelectionDto`, the client methods from Task 6.
- Produces on `ChatViewModel`: `ObservableCollection<ProviderProfileDto> Providers`, `ProviderProfileDto? SelectedProvider` (filters the model list and saves the selection), `SelectedModel` (saves the selection). Send path captures both at the start of `SendCoreAsync` and passes them to `SendStreamingAsync`.

- [ ] **Step 1: Write the failing tests**

New file `tests/Eling.Desktop.Tests/ChatProviderSelectionTests.cs`, reusing the stub-handler + `ChatViewModel` construction pattern from `ChatHistoryExpansionTests`:

```csharp
[Fact]
public async Task Load_SelectsTheActiveProvider()
{
    var vm = CreateViewModel();
    await vm.LoadAsync();
    Assert.Equal("p1", vm.SelectedProvider!.Id);
    Assert.Contains("m1", vm.Models);
}

[Fact]
public async Task OpeningAChat_RestoresItsProviderAndModel()
{
    var vm = CreateViewModel();
    await vm.LoadAsync();
    vm.SelectedRow = vm.SidebarItems.Single(r => r.ChatId == "c1");
    for (var i = 0; i < 100 && vm.SelectedModel != "m2"; i++) await Task.Delay(20);
    Assert.Equal("p2", vm.SelectedProvider!.Id);
    Assert.Equal("m2", vm.SelectedModel);
}

[Fact]
public async Task ChangingTheProvider_ReloadsItsModels()
{
    var vm = CreateViewModel();
    await vm.LoadAsync();
    vm.SelectedProvider = vm.Providers.Single(p => p.Id == "p2");
    Assert.Contains("m2", vm.Models);
    Assert.DoesNotContain("m1", vm.Models);
}

[Fact]
public async Task ChangingTheModel_PersistsForAnExistingChat()
{
    var handler = ...; // records PUT bodies
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    vm.SelectedRow = vm.SidebarItems.Single(r => r.ChatId == "c1");
    for (var i = 0; i < 100 && vm.SelectedModel != "m2"; i++) await Task.Delay(20);
    vm.SelectedModel = "m1";
    Assert.Contains("\"model\":\"m1\"", handler.LastSelectionBody);
}

[Fact]
public async Task Send_IncludesProviderAndModel()
{
    var handler = ...; // records the stream request body
    var vm = CreateViewModel(handler);
    await vm.LoadAsync();
    vm.SelectedProvider = vm.Providers.Single(p => p.Id == "p2");
    vm.SelectedModel = "m2";
    vm.Input = "hello";
    await vm.SendCommand.Execute().FirstAsync().ToTask();
    Assert.Contains("\"providerId\":\"p2\"", handler.LastStreamBody);
    Assert.Contains("\"model\":\"m2\"", handler.LastStreamBody);
}
```

The stub serves: `GET /api/agent/provider/profiles` (`p1` Alpha active with `["m1"]`, `p2` Beta with `["m2"]`), `GET /api/agent/chats/` (chat `c1`), `GET /api/agent/chats/c1` (history), `GET /api/agent/chats/c1/selection` (`p2`, `m2`), `PUT /api/agent/chats/c1/selection` (record body), `POST /api/agent/chats/stream` (record body, return an empty SSE stream), and `GET /api/agent/workspaces/`.

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~ChatProviderSelectionTests"`
Expected: build failure - the members do not exist.

- [ ] **Step 3: Implement the pickers and persistence**

- Replace `LoadModelsAsync` with `LoadProvidersAsync`: fetch the profiles, keep the selected id if it still exists, otherwise select the active profile; rebuild `Models` from that profile.
- `SelectedProvider` setter: rebuild `Models`; keep a model that belongs to the new provider, else select its preferred model; when not restoring and `_current.ChatId` is set, save the selection.
- `SelectedModel` setter: keep `RaiseAndSetIfChanged`, replace `SaveModelAsync` with `SaveSelectionAsync` (PUT selection for `_current.ChatId`, skipped while `_suppressSelectionSave`).
- In `LoadHistoryIntoAsync` (after history loads) call `LoadChatSelectionAsync(chatId)`: GET the selection, then set provider/model with `_suppressSelectionSave = true` (also inserting a stored model that is not cached).
- `SendCoreAsync(ChatSession session, string workspace, string text, string? providerId, string? model)`; `SendAsync` and `_pendingRetry` pass the captured values; the stream call becomes `SendStreamingAsync(workspace, text, session.ChatId, providerId, model, HandleEvent, token)`.
- `ChatView.axaml`: the sidebar grid becomes `Auto,*,Auto,Auto`; add a Provider `ComboBox` (ItemTemplate showing `Name`) in the new row and keep the model `ComboBox` below it.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~ChatProviderSelectionTests|FullyQualifiedName~AgentApiTests|FullyQualifiedName~ChatNewChatSidebarTests|FullyQualifiedName~ChatHistoryExpansionTests"`
Expected: all passed.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add src/desktop/Eling.Desktop/ViewModels/ChatViewModel.cs src/desktop/Eling.Desktop/Views/ChatView.axaml tests/Eling.Desktop.Tests/ChatProviderSelectionTests.cs`
`git commit -m "feat(desktop): pick provider and model per chat"`

---

### Task 9: Final verification and docs

**Files:**
- Modify: `docs/superpowers/specs/2026-12-13-multi-provider-per-chat-design.md` (implementation notes, if any)
- Test: none new

- [ ] **Step 1: Build every affected project**

Run: `dotnet build Eling.slnx`
Expected: 0 errors.

- [ ] **Step 2: Run the affected test classes**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~AgentProviderTests|FullyQualifiedName~AgentChatTests|FullyQualifiedName~ProviderStoreTests|FullyQualifiedName~LlmProviderIdTests|FullyQualifiedName~AgentProviderSelectionTests"`
Then: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~SettingsProviderTests|FullyQualifiedName~SettingsViewModelTests|FullyQualifiedName~ChatProviderSelectionTests|FullyQualifiedName~AgentApiTests"`
Expected: all passed.

- [ ] **Step 3: Record implementation notes in the spec**

The spec is already approved and linked to this plan. If implementation deviates from it, update the spec with the specific deltas before finishing (the spec is a living doc).

- [ ] **Step 4: Manual QA checklist (desktop relaunch required)**

Rebuild and relaunch the desktop, then: add a second provider in Settings -> Set active -> open a chat -> pick the second provider and a model -> send -> reopen the chat and confirm both pickers are restored -> delete that provider and confirm the chat falls back to the active profile without errors.

- [ ] **Step 5: Commit**

Under a green commit lease: `git add docs/superpowers/specs/2026-12-13-multi-provider-per-chat-design.md`
`git commit -m "docs: link the multi-provider plan from its spec"`
