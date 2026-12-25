# Multi Provider Profiles with Per-Chat Model Selection - Design

- **Date:** 2026-12-13
- **Status:** Approved 2026-12-14; implementation plan: `docs/superpowers/plans/2026-12-14-multi-provider-per-chat.md`
- **Amended by:** `2026-12-25-claude-code-engine-and-settings-design.md` (provider kinds; list order replaces the active profile)
- **Approach:** A - backend-owned provider profiles, per-chat selection persisted on the chat record
- **Target layers:** `Eling.Backend` (provider store, agent turn, endpoints), `Eling.Desktop` (settings, chat), `Eling.Backend.Tests`, `Eling.Desktop.Tests`

## Problem

Eling stores one AI provider slot (`agent-provider.json`: base URL, model, API key, cached models). A user who runs more than one OpenAI-compatible endpoint (local Ollama, a remote gateway, OpenRouter, ...) must overwrite the configuration to switch, and the desktop chat model picker writes the chosen model back into that single global slot, so every chat is forced onto the same model.

The user wants two things:

1. Configure several providers side by side (add / edit / delete).
2. Pick the model per conversation, and have each chat remember its choice.

## Prior art

`docs/superpowers/specs/2026-09-22-multi-ai-provider-profiles-design.md` (Status: Proposed, never implemented) already designed named provider profiles with one active profile and legacy `/api/agent/provider` routes wrapping it. Its resolution path explicitly deferred per-request provider selection ("no per-request provider selection"), and listed per-workspace pinning as out of scope.

This design keeps that profile model and extends it with per-chat selection. It supersedes that spec's deferral of provider selection, not its profile-management decisions (document shape, migration, invariants, route layout), which are reused here.

## Goals

- Persist multiple named OpenAI-compatible provider profiles on the backend.
- Keep one active profile for legacy routes and as the default for new chats.
- Let a chat carry its own provider + model selection, chosen from the desktop chat screen.
- Restore that selection when the chat is reopened.
- Migrate existing single-provider installs without user action or data loss.
- Keep API keys server-side; clients only ever see `hasKey`.

## Non-goals

- Native non-OpenAI wire protocols (Anthropic, Gemini). All profiles remain OpenAI-compatible behind `IProviderClient` / `IChatGateway`.
- Per-workspace pinning, automatic failover, or fan-out across providers.
- A dashboard provider UI: the dashboard does not call `/api/agent/provider` today.
- Reworking the semantic judge provider (`SemanticJudgeStore` owns its own config file).
- Managing provider profiles from the MCP host.

## Anti-goals

- Writing an API key into any response, log line, chat record, or desktop settings file.
- Switching the global provider as a side effect of picking a model in chat (the current behaviour, which races when two chats run at once).
- A desktop-only provider list that other clients cannot see.

## Constraints

- Chat turns run in the backend (`AgentTurnService`), so the backend must know which provider/model a turn uses.
- Streaming and non-streaming chat share `SendMessageRequest` (`/api/agent/chats`, `/{id}/messages`, `/stream`).
- Chat history is one JSON file per chat (`BackendChatStore`, `ChatRecord`); adding properties is backward compatible because `System.Text.Json` ignores unknown members and defaults missing ones.
- Desktop types that notify changes must derive from `ReactiveObject` (`CodeOrganizationConventionTests.DesktopTypes_DoNotHandRollChangeNotification`).
- Multi-parameter records are declared one parameter per line (convention test).
- Every catch block logs (standing convention).
- API keys never leave the backend store except to the outbound provider request.
- Persisted JSON files stay indented (standing rule).
- The provider file lives in the machine-global agent directory (`DashboardServices`), not in a project.

## Approaches

**A - Backend-owned profiles + per-chat selection on the chat record (chosen).**
`ProviderStore` becomes a profile store; `SendMessageRequest` carries an optional `providerId`/`model`; `ChatRecord` stores the selection; `AgentTurnService` resolves it per turn. Desktop gets a profile manager in Settings and a provider-aware model picker in Chat.
Trade-off: the widest change (backend + desktop), but it is correct when several chats run against different providers, works for any client, and keeps keys in one place.

**B - Backend-owned profiles + desktop-local per-chat selection.**
Smaller backend change (`ChatRecord` untouched), but a chat opened on another machine or after resetting desktop settings loses its model, and two clients can disagree about the same chat.

**C - Single provider + global model picker.** Rejected: does not satisfy "add several".

B was rejected because the user chose "per conversation, remembered when reopened"; C because it does not meet the core request.

## Data model

### Provider profiles

`agent-provider.json` becomes a profiles document (serialized with `JsonDefaults.Shared`, same as today):

```json
{
  "version": 2,
  "activeProfileId": "01j...",
  "profiles": [
    {
      "id": "01j...",
      "name": "Ollama local",
      "baseUrl": "http://127.0.0.1:11434/v1",
      "model": "qwen3",
      "apiKey": "...",
      "modelsCached": ["qwen3"]
    }
  ]
}
```

| Field | Rules |
|-------|-------|
| `id` | `LlmProviderId` - a strongly typed ULID id following the same standard as `MemoryId`/`SkillId`: `readonly record struct`, validating constructor (`ArgumentException.ThrowIfNullOrWhiteSpace` + `Ulid.TryParse`), `NewId()`, `Parse`, `TryParse`, null-safe `ToString`, declared with the provider domain in `Eling.Backend.Agent`. A `LlmProviderIdJsonConverter` (same shape as `MemoryIdJsonConverter`) keeps every JSON boundary - the provider document, chat records, HTTP bodies - at the plain lowercase ULID string, so no file format changes. Generated by the store; never reused. |
| `name` | Required, unique case-insensitive, max 64 chars |
| `baseUrl` | Required for a usable profile, same validation as today |
| `model` | Optional; the profile's preferred model, used when a chat has none |
| `apiKey` | Write-only; returned only as `hasKey` |
| `modelsCached` | Per-profile cache, same semantics as today |

Invariants (from the 2026-09-22 spec):

- At least one profile remains; deleting the last one is rejected (400).
- Deleting the active profile promotes the first remaining profile in stable file order.
- Empty or omitted `apiKey` on update keeps the stored key, per profile.
- `null`/omitted `baseUrl` or `model` on update leaves the field unchanged.

Empty state: a store with no profiles is legal on disk (fresh install, or a legacy file that was empty), and a profile with a blank `baseUrl` is legal but counts as unconfigured. A missing `activeProfileId`, or one pointing at a deleted profile, is repaired on load by promoting the first profile in file order (nothing to promote when the list is empty). Legacy `PUT /api/agent/provider/` on an empty store creates a `Default` profile and activates it, so legacy routes keep today's behaviour: GET returns empty fields, PUT configures. Deleting the only profile is rejected (400); deleting an id that does not exist is 404.

### Chat selection

`ChatRecord` gains two nullable properties:

```csharp
public LlmProviderId? ProviderId { get; set; }
public string? Model { get; set; }
```

Both `ProviderId` and the provider document's `id` are `LlmProviderId` in process; the converter on the type keeps the persisted JSON a plain string (backward compatible with existing chat files, which simply lack the property). An id that is unparseable or unknown is treated as "no provider" and falls back to the active profile. The desktop DTOs keep `string Id` because `Eling.Desktop` references `Eling.Core` only and cannot see a backend type.

`ChatSummary` does not change; the desktop reads the selection through a dedicated endpoint.

## Migration

On `ProviderStore.Load`, deserialize into a document that tolerates both shapes. When the file has the legacy single-provider fields and no profiles:

1. Copy the original file to `agent-provider.json.bak` (once; never overwrite an existing backup).
2. Create one profile named `Default` with a fresh ULID, carrying `baseUrl`, `model`, `apiKey`, `modelsCached`.
3. Set it active and save the v2 document.

`StoreMigration.MoveFileIfNeeded` keeps running first, unchanged. An unreadable file is logged and left alone, as today.

## Backend API

### Legacy routes (unchanged shape, operate on the active profile)

| Method | Path | Behaviour |
|--------|------|-----------|
| GET | `/api/agent/provider/` | Active profile view: `baseUrl`, `model`, `hasKey`, `modelsCached` |
| PUT | `/api/agent/provider/` | Merge into the active profile (same null/empty rules as today) |
| POST | `/api/agent/provider/models` | Fetch + cache models for the active profile |
| POST | `/api/agent/provider/test` | Probe the active profile, optional ad-hoc override body |

### Profile routes

| Method | Path | Behaviour |
|--------|------|-----------|
| GET | `/api/agent/provider/profiles` | List `id`, `name`, `baseUrl`, `model`, `hasKey`, `modelsCached`, `isActive` |
| POST | `/api/agent/provider/profiles` | Create `{name, baseUrl, model?, apiKey?, activate?}` |
| PUT | `/api/agent/provider/profiles/{id}` | Update `{name?, baseUrl?, model?, apiKey?}` |
| DELETE | `/api/agent/provider/profiles/{id}` | Delete; reject the last one; promote when active |
| POST | `/api/agent/provider/profiles/{id}/activate` | Set active |
| POST | `/api/agent/provider/profiles/{id}/models` | Fetch + cache models for that profile |
| POST | `/api/agent/provider/profiles/{id}/test` | Probe that profile; optional `{baseUrl, model, apiKey}` override like the legacy route (empty key falls back to the stored one) |

Errors: unknown id -> 404; duplicate name -> 400; delete last -> 400. Concurrent desktop clients are last-write-wins, as today.

### Chat routes

- `SendMessageRequest` gains `string? ProviderId` and `string? Model` (optional, at the end of the record).
- `GET /api/agent/chats/{id}/selection` -> `{ providerId, model }` (404 unknown chat).
- `PUT /api/agent/chats/{id}/selection` with `{ providerId, model }` replaces both fields (a `null` clears that field, which resets the chat to the active-profile default); a non-null `providerId` must name an existing profile or the call is 400; 404 for an unknown chat. The turn path keeps per-field merge semantics for `SendMessageRequest` (null = keep), because a send may carry only one of the two.

## Resolution path

- `ProviderStore` exposes `GetActive()`, `SetActive(id)`, `List()`, `Create(...)`, `Update(id, ...)`, `Delete(id)`, `TryGetConfig(id, out baseUrl, out model, out apiKey)`, `SetModelsCached(id, models)`. Id parameters are `LlmProviderId`, and endpoints parse the route value with `LlmProviderId.TryParse` (400 on an invalid id, 404 when no profile matches). `TryGetConfig(out ...)` keeps its current signature and resolves the active profile.
- `AgentTurnService.RunTurnAsync` receives the optional selection. After `GetOrCreate`, a non-null `providerId`/`model` is written onto the chat and saved, so the choice sticks even before the next message.
- Model resolution per hop: the chat's `Model` when set; otherwise the resolved profile's `Model`; otherwise `"default"`.
- Provider resolution: the chat's `ProviderId`; when missing or unknown, the active profile. The active profile is only the default for a new chat and the fallback when a chat's provider is gone - an existing chat always uses the provider it remembered. If the chat's provider no longer exists, the profile's model is used rather than the stale chat model, so a deleted provider cannot pin a turn to a model the fallback provider does not serve. The stale id is not rewritten when a profile is deleted; the desktop maps it to the active profile for display, and the next send persists the effective selection.
- A client may send `model` without `providerId`; resolution then combines the chat's (or active) provider with that model. `SingleShotRequest.ProviderId` carries the resolved provider id.
- `SingleShotRequest` gains `string? ProviderId`. `MeaiChatGateway` resolves base URL + key through `ProviderStore.TryGetConfig(request.ProviderId, ...)`; the fallback lives inside the store, so the gateway stays a thin adapter.
- DI registration shape is unchanged (one `ProviderStore` singleton, one `IChatGateway`).

## Desktop UI

### Settings (`SettingsView.axaml` / `SettingsViewModel`)

The single Provider card becomes a profile manager, mirroring the 2026-09-22 spec:

- Profile selector (ComboBox of names) plus **New** and **Delete** (confirm dialog; disabled when only one profile exists).
- Form: name, base URL, API key (password box, empty = keep), model ComboBox with **Fetch models**, **Test**, **Save**. **Test** probes the form values as typed (falling back to the stored key when the key field is empty), so an OK result describes what is on screen, not a different saved config.
- **Set active** button; the status line names the active profile.
- Selecting a profile loads it into the form without activating it.
- `ElingApiClient` gains `ListProfilesAsync`, `CreateProfileAsync`, `UpdateProfileAsync`, `DeleteProfileAsync`, `ActivateProfileAsync`, profile-scoped `FetchModelsAsync(id)` and `TestProviderAsync(id)`; existing provider methods stay for the legacy routes.
- DTO (one parameter per line):

```csharp
public record ProviderProfileDto(
    string Id,
    string Name,
    string? BaseUrl,
    string? Model,
    bool HasKey,
    bool IsActive,
    List<string> ModelsCached);
```

### Chat (`ChatView.axaml` / `ChatViewModel`)

- The chat header has two pickers: **Provider** (every configured profile) and **Model** (the selected provider's models: `modelsCached` plus its preferred `Model` when not cached). Selecting a provider filters the model list, so duplicate model ids on different providers cannot collide.
- Both are remembered per chat: `ProviderId` and `Model` live on the chat record. On chat open, `GET /{id}/selection` restores both pickers. A stored provider that no longer exists falls back to the active profile and the model list follows it; a stored model missing from that provider's list is still shown so the choice stays visible.
- A new chat starts on the active profile and its preferred model.
- For an existing chat, a picker change persists through `PUT /{id}/selection`. For a new chat it is held in memory and sent with the first message.
- `SendMessageAsync` / `SendStreamingAsync` include `providerId` and `model` in the payload.
- The model list loads from the selected profile's `modelsCached`; it does not auto-fetch on startup (Fetch lives in Settings).

## Testing

Backend (`tests/Eling.Backend.Tests`, extend `AgentProviderTests` or add a profile test class):

1. Migration: legacy file -> one `Default` profile, active; legacy GET returns the same shape; `.bak` written once.
2. Profile CRUD over HTTP; `hasKey` never leaks `apiKey`.
3. Activate: legacy GET/PUT/models/test follow the active profile.
4. Per-profile key: empty `apiKey` on profile B keeps B's key and does not touch A.
5. Delete active promotes another profile; delete last is 400.
6. Models/test per profile against the existing stub provider.
7. Chat selection: send with `providerId`/`model` persists on the chat; `GET/PUT selection` round-trips; a turn after reopening uses the stored model; the chat JSON still stores `ProviderId` as a plain string (converter), readable by an old build.
8. Deleted provider falls back to the active profile and its model.
9. Legacy contract: existing round-trip / no-leak / models / test tests keep passing unchanged.

Desktop (`tests/Eling.Desktop.Tests`, ViewModel-level with the stub HTTP handler):

10. Settings: load profiles, select one, save calls PUT for that id; fetch/test hit the profile-scoped routes; delete and activate.
11. Chat: opening a chat restores its provider and model pickers; changing the provider reloads the model list; changing either persists for an existing chat; sending includes `providerId`/`model`.

## Verification

- `dotnet build` of the affected projects; lite test runs for the changed test classes (standing rule: changed tests only, full suite only when asked).
- Desktop: rebuild + relaunch after the change (standing preference), then manually confirm: add a profile, set active, pick its model in a chat, send, reopen the chat, selection restored.
- Frontend is untouched, so no `tsc`/dashboard checks are required.

## Security

- API keys stay in the backend profile file; views expose `hasKey` only.
- Never log keys or request bodies that may contain them.
- Chat records hold provider id + model only, never a key.
- No new network surface beyond the existing local HTTP API.

## What is left to the builder

- Exact file split (new `ProviderProfile` type, endpoint class layout, test class names).
- Whether the profiles document lives in the same file or a new `agent-providers.json` (this design keeps one file with a version field; the 2026-09-22 spec proposed a new file - either is acceptable if migration is lossless).
- Migration backup naming and error handling details.
- How the Settings card is laid out within the existing single-column Avalonia view.
- Whether `ChatSummary` should also carry the selection later (not needed now).
