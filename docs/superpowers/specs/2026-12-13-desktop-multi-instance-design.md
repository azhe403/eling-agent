# Desktop Multi-Instance Backends - Design

**Date:** 2026-12-13
**Status:** Approved 2026-12-14 (implementation plan: `docs/superpowers/plans/2026-12-14-desktop-multi-instance.md`)
**Approach:** Per-instance live contexts behind a sidebar switcher (UI Variant A)

## Problem

`Eling.Desktop` talks to exactly one backend. `BackendSupervisor.EnsureBackendRunningAsync` probes `localhost:4417`, then `localhost:4317`, and spawns a local backend when neither answers. The "Backend URL" field in Settings is written to `desktop-settings.json` but is never read when a connection is opened, so it does nothing today. A user who runs Eling on several PCs cannot register those machines, switch between them, or keep work running on one while looking at another.

## Intent

Let the user register any number of Eling backends as named **instances**, stored client-side in the desktop settings, keep each opened instance's UI state alive, and switch between them from the sidebar. The local backend ("This PC") stays a first-class instance with today's auto-detect/spawn behaviour.

## Goals

- Named instances persisted client-side (`desktop-settings.json`, user scope), with one active instance.
- Sidebar instance switcher: status dot per instance, active highlight, add entry (UI Variant A, chosen over a tab strip).
- Each opened instance owns its connection, API client, SSE client and page view models; switching preserves state (a "tab" model rendered as a switcher).
- Local instance keeps auto-detect/spawn; remote instances connect straight to their URL and never spawn anything.
- Migrate the existing `backendUrl` setting into an instance so no intent is lost.
- Settings gains an Instances manager; the Provider card operates on the active instance.
- Persisted UI state (memory filters, sort, codebase tabs, workspace grouping) is keyed per instance id, migrating the legacy single set to the local instance.

## Non-goals

- Multiple windows. One window and one tray stay; a window-per-instance shell can be layered on later.
- Authentication or tokens for remote backends - v1 stores name and address only.
- LAN discovery or pairing.
- Merging data from several instances at once - each instance shows only its own backend.
- Any backend change: instances are a desktop concept.

## Terminology

- **Instance**: one Eling backend the desktop can talk to, shown to the user as a name plus, except for the local one, an address.
- The UI says "Instance" only. "Provider" stays the LLM endpoint configured inside a backend; "workspace" stays a workspace of one backend.

## Data model

`desktop-settings.json` gains instance fields (same document that already holds `backendUrl`, window bounds and UI state):

```json
{
  "instances": [
    { "id": "01J...", "name": "This PC", "url": null },
    { "id": "01J...", "name": "PC Kantor", "url": "http://192.168.1.10:4417" }
  ],
  "activeInstanceId": "01J...",
  "instanceUiStates": {
    "01J...": { "memoryUi": { }, "workspaceSort": { }, "codebaseUi": { }, "workspaceGroupMode": "Repo" }
  }
}
```

| Field | Rules |
|-------|-------|
| `id` | Stable ULID, generated on create |
| `name` | Required, trimmed, unique case-insensitive, max 64 chars |
| `url` | `null` = the local instance (the supervisor decides the base URL); otherwise an absolute `http`/`https` URL, normalized (scheme added when missing, trailing slash stripped), unique across instances |

Invariants:

- The local instance ("This PC") is always present and cannot be removed; remote instances can. Every instance can be renamed.
- Deleting the active instance activates the first remaining one (stable list order).
- Removing an instance drops its `instanceUiStates` entry.
- Duplicate name or duplicate URL is a validation error shown inline.

## Migration

When `instances` is missing or empty:

1. Seed the local instance (`name: "This PC"`, `url: null`).
2. If the legacy `backendUrl` is non-empty, add an instance named after its host (fallback `"Remote"`) with the normalized URL.
3. Keep `activeInstanceId` on the local instance. `backendUrl` was never applied at runtime, so activating the migrated remote entry would change startup behaviour on upgrade; the user can click it. (Call: migration must not change behaviour.)
4. Move the legacy top-level UI state (`memoryUi`, `workspaceSort`, `codebaseUi`, `workspaceGroupMode`) into the local instance's `instanceUiStates` entry: it was produced while connected to the local backend, because `backendUrl` never took effect.
5. Write the document once. The legacy `backendUrl` field stays in the file, ignored, for rollback safety.

A corrupt settings document behaves as today: defaults are used, nothing throws.

## Architecture

```
Root provider (app lifetime)
├─ MainViewModel (shell, singleton): nav, sidebar, header status, exposes Instances
├─ InstancesViewModel (singleton): instance list, active instance, add/rename/remove
│   ├─ InstanceConnection per registered instance (eager): address + health probe + status
│   └─ InstanceContext per opened instance (its own child service provider)
│       ├─ ElingApiClient (base URL = instance)
│       ├─ SseClient (only while the instance is active)
│       ├─ ChatViewModel, FoldersViewModel, CodebaseViewModel, MemoryViewModel,
│       │   ApprovalsViewModel, CodebaseFileViewModel
│       └─ lazily created on first activation; kept alive until removed
└─ SettingsViewModel (shell): Instances card + Provider card for the active instance
```

- **Extract `MemoryViewModel` from `MainViewModel`.** `MainViewModel` keeps only shell concerns (navigation, sidebar collapse, active section, status text, instances). The memory page fields, commands and dialogs move to `MemoryViewModel`, resolved per instance. The memory panel and its dialogs in `MainWindow.axaml` retarget from `$parent[Window].((vm:MainViewModel)DataContext)` to their own `MemoryViewModel` data context. This is the one large but mechanical refactor.
- **Per-instance scope.** `InstanceContextFactory` gives each opened instance its own child `ServiceProvider` (built from a per-instance `ServiceCollection` seeded with the descriptor, the connection and the shared singletons as existing instances). Refined 2026-12-14 from the earlier `IServiceScope` wording: same isolation, but the instance's values are ordinary registrations instead of a mutable scope holder. `ElingApiClient` changes from singleton to per-instance; the page view models (`ChatViewModel`, `FoldersViewModel`, `CodebaseViewModel`, `MemoryViewModel`) stay transient but are resolved inside the instance provider instead of the root provider. `BackendSupervisor`, `DesktopSettingsStore` and `InstancesViewModel` stay singleton.
- **Every backend-touching view model is instance-scoped.** The named page VMs are examples, not the list: `ApprovalsViewModel` and `CodebaseFileViewModel` inject `ElingApiClient` too and move into the scope with it. `CodebaseViewModel`'s rebuild stream must read the instance's base URL, not `BackendSupervisor.BaseUrl` directly, or a remote instance would drive the local backend. `MainViewModel`'s connection details come from the active instance as well.
- **No scoped dependency leaks upward.** `MainViewModel` and `SettingsViewModel` must not inject `ElingApiClient` directly; they go through `InstancesViewModel.ActiveContext`. A singleton holding a scoped service is the classic captive-dependency bug this split must avoid.
- **Address resolution.** `InstanceConnection` resolves the base URL: local instance → `BackendSupervisor.EnsureBackendRunningAsync()` (probe 4417/4317, spawn if needed, unchanged); remote instance → its configured URL, never spawn. `ElingApiClient` receives the resolved address instead of the supervisor.
- **Two tiers per instance.** `InstanceConnection` (address + health) is cheap and exists for every registered instance from startup, so the switcher dots are live even for instances never opened. `InstanceContext` (scope, page VMs, SSE) is heavy and is created lazily on first activation.
- **The health probe never spawns.** The dot probe uses a probe-only path on `BackendSupervisor` with no spawn side effect, so a remote active instance at startup never spawns the local backend, and testing "This PC" cannot start one either. The local dot stays red until the user activates it - activation is what runs today's spawn path.
- **Lifecycle.**
  - Startup: load instances, activate `activeInstanceId` (fallback: first). Only the active instance initializes. A remote active instance means no local backend is spawned at startup.
  - Switch: get-or-create the target context; initialize on first use (connect, load workspaces/memories/chat, start SSE); move SSE from the previous instance to it.
  - SSE runs only for the active instance. Inactive instances keep their data and any in-flight chat turn (chat streaming is an ordinary HTTP stream owned by the chat session, not SSE); a background turn keeps running and updates its own rows. On activation an instance refreshes and restarts SSE, so events missed while hidden are reconciled.
  - Health: a 30 s probe of `GET /health` (3 s timeout, probe-only) per instance colours the switcher dots (green = healthy, red = unreachable, grey = not checked yet).
  - Remove (remote only): confirm, cancel running work, dispose the scope, drop the entry and its UI-state entry, activate the first remaining instance when needed.
  - App exit: dispose every context (existing `MainViewModel.Dispose` path).

## UI

Sidebar, above the nav (Variant A):

```
┌────────────────────┬──────────────────────────────────────┐
│ 🧠 Eling           │  Eling / Chat          ● connected   │
│ ● This PC          │                                      │
│ ● PC Kantor        │                                      │
│ ○ Laptop           │        (active instance pages)       │
│ + Add instance     │                                      │
│ ─────────────────  │                                      │
│ 💬 Chat            │                                      │
│ 📁 Workspaces      │                                      │
│ 📚 Codebase        │                                      │
│ 🧠 Memories        │                                      │
│ ⚙ Settings         │                                      │
└────────────────────┴──────────────────────────────────────┘
```

- Each row: status dot, name with ellipsis, tooltip with the address; active row highlighted. The list scrolls when long.
- "+ Add instance" opens an inline form under the list (name, address, Add/Cancel); validation errors inline. The sidebar form has no Test button to save space. It creates remote instances only - the local instance is always present and cannot be removed.
- Header pill shows `<instance name> · <connection status>`.
- Settings → Instances card: full list with Rename / Remove (confirm, remote only), active marker, and an add form with an optional **Test connection** before adding. The old Backend URL card is removed.
- Activating an unreachable instance shows the existing page-level error with Retry; the dot stays red until a probe succeeds.

## Testing

`Eling.Desktop.Tests`:

1. `DesktopSettingsStoreTests`: migration (no file; legacy `backendUrl` only; legacy UI state moved to the local instance; instances already present; corrupt file); instances round-trip; active id fallback; per-instance UI state round-trip.
2. New `InstancesViewModelTests`: add/rename/remove/activate; name and URL validation (empty, duplicate, invalid URL, normalization); the local instance cannot be removed; active promotion on delete; removing drops the UI-state entry.
3. New `InstanceConnectionTests`: local resolves through the supervisor; the probe path never spawns; remote uses its URL.
4. Existing `SettingsViewModelTests` updated for the Instances card; all other desktop tests keep passing.

Manual QA checklist (in the plan): add a second instance against a running backend, switch back and forth and verify state is preserved, start a chat turn, switch away and back, kill a remote backend and verify the offline state, restart the app and verify the active instance is restored.

## Security

- Instances store only name and address; no secrets. Provider API keys stay on each backend, as today.
- A remote Eling backend is an unauthenticated HTTP peer on the LAN; adding one means trusting that host. Token support is a follow-up, noted as a known risk.
- `desktop-settings.json` remains in the user-scope config directory.

## Open follow-ups

- Window per instance (reuse the same per-instance contexts).
- Per-instance auth tokens.
- LAN discovery / pairing.
- Preserving view-local state (scroll, focus) across switches - v1 swaps data contexts, so views may reset.
