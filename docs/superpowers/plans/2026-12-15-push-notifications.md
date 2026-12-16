# Push Notifications Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans in this harness. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver attention notifications outside the app - Web Push from the dashboard, a native Windows toast from the desktop - as opt-in channels over the existing notification feed.

**Architecture:** The feed stays the single source of truth. A subscription store in the shared central agent directory plus a dispatcher on `NotificationBroadcaster` sends Web Push only for new unread entries; the dashboard registers a service worker and manages its subscription through REST. The desktop shows a `Shell_NotifyIcon` balloon when the window is inactive and the person opted in.

**Tech Stack:** .NET 10 / ASP.NET Core minimal APIs, WebPush NuGet, xUnit, Next.js 16 + React 19 + vitest, Avalonia 12 + ReactiveUI.

**Spec:** `docs/superpowers/specs/2026-12-15-push-notifications-design.md`

## Global Constraints

- Every REST response rides the standard envelope `{ code, message, data }`; 204 for no-content mutations.
- Push is for unread/attention entries only; activity entries are born read and never push.
- The first snapshot after a dispatcher start never pushes (no backlog replay).
- One push per attention id, unless its `ReadAt` was cleared by a dedupe upsert.
- A push failure never fails the notification write or the producing action; log and continue.
- 404/410 from a push service removes that subscription; anything else keeps it.
- VAPID private key never leaves the backend and is never returned by an endpoint.
- Subscriptions are machine-scoped, in `CentralAgentDirectory.Resolve()`.
- Dashboard display opt-in stays `eling.notifications.enabled`; the push opt-in is `eling.notifications.push`.
- The desktop in-app toast (`LatestToast`) stays; the OS toast is additive.
- Test-after-code is this workspace's standing preference: production code, then its tests, then run them.
- Verify the dashboard with `pnpm --filter eling-dashboard exec tsc --noEmit` and vitest; never `pnpm build` / `next build` while 4427 runs.
- Backend verification uses filtered `dotnet test`, never the full suite.
- One layer per commit; take the commit lease before staging, stage only this task's paths through a temporary index, never `--no-verify`, release the lease right after the commit.
- Update `CHANGELOG.md` as part of the change set.

## Review Focus

1. **No double delivery.** A focused dashboard client must not get a push notification for a frame SSE already showed. Pinned by the `sw.js` client check and the dispatcher test `DoesNotPushActivityEntries`.
2. **No backlog replay.** Restarting the backend must not re-push every unread approval. Pinned by `Dispatcher_FirstSnapshot_SeedsWithoutPushing`.
3. **One push per attention.** Frames repeat full snapshots. Pinned by `Dispatcher_PushesOncePerId_AndAgainWhenReadAtIsCleared`.
4. **Dead subscriptions.** A 410 must prune, a 500 must not. Pinned by `Sender_PrunesGoneSubscription_KeepsServerError`.
5. **Opt-in and window gating.** No OS toast while the window is active or the setting is off. Pinned by the desktop VM gating tests.

---

## File Structure

**Backend (Core)**
- `src/backend/Eling.Core/Notifications/WebPushSubscription.cs` - record.
- `src/backend/Eling.Core/Notifications/IWebPushSubscriptionStore.cs` - contract.
- `src/backend/Eling.Core/Notifications/JsonWebPushSubscriptionStore.cs` - file store.
- `tests/Eling.Core.Tests/JsonWebPushSubscriptionStoreTests.cs`

**Backend (host)**
- `src/backend/Eling.Backend/Notifications/WebPushOptions.cs` - VAPID config resolution.
- `src/backend/Eling.Backend/Notifications/WebPushSender.cs` - send to all subscriptions.
- `src/backend/Eling.Backend/Notifications/WebPushDispatcher.cs` - new-attention trigger.
- `src/backend/Eling.Backend/Notifications/WebPushEndpoints.cs` - REST surface.
- `src/backend/Eling.Backend/Eling.Backend.csproj` - WebPush package.
- `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs` + `DashboardRoutes.cs` - DI + start.
- `tests/Eling.Backend.Tests/WebPushEndpointTests.cs`
- `tests/Eling.Backend.Tests/WebPushDispatcherTests.cs`

**Dashboard**
- `src/frontend/Eling.Dashboard/public/sw.js`
- `src/frontend/Eling.Dashboard/src/components/notifications/web-push.ts`
- `src/frontend/Eling.Dashboard/src/components/notifications/web-push.test.ts`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-provider.tsx`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-panel.tsx`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-types.ts`

**Desktop**
- `src/desktop/Eling.Desktop/Services/INativeToastService.cs`
- `src/desktop/Eling.Desktop/Services/WindowsBalloonToastService.cs`
- `src/desktop/Eling.Desktop/Services/DesktopSettingsStore.cs`
- `src/desktop/Eling.Desktop/ViewModels/NotificationCenterViewModel.cs`
- `src/desktop/Eling.Desktop/ViewModels/MainViewModel.cs`
- `src/desktop/Eling.Desktop/Views/MainWindow.axaml` + `.axaml.cs`
- `src/desktop/Eling.Desktop/Program.cs`
- `tests/Eling.Desktop.Tests/NotificationCenterViewModelTests.cs`

---

### Task 1: Core subscription store

**Files:**
- Create: `src/backend/Eling.Core/Notifications/WebPushSubscription.cs`
- Create: `src/backend/Eling.Core/Notifications/IWebPushSubscriptionStore.cs`
- Create: `src/backend/Eling.Core/Notifications/JsonWebPushSubscriptionStore.cs`
- Test: `tests/Eling.Core.Tests/JsonWebPushSubscriptionStoreTests.cs`

**Interfaces:**
- Produces: `WebPushSubscription(string Endpoint, string P256dh, string Auth, string? Label, DateTimeOffset CreatedAt)`.
- Produces: `IWebPushSubscriptionStore { Task<IReadOnlyList<WebPushSubscription>> ListAsync(CancellationToken ct = default); Task UpsertAsync(WebPushSubscription subscription, CancellationToken ct = default); Task<bool> RemoveAsync(string endpoint, CancellationToken ct = default); Task<int> RemoveManyAsync(IReadOnlyCollection<string> endpoints, CancellationToken ct = default); }`
- Produces: `JsonWebPushSubscriptionStore(string filePath, TimeProvider? time = null, ILogger<JsonWebPushSubscriptionStore>? logger = null)`; mutex `Global\eling-web-push-subscriptions`; newest first by `CreatedAt`.

- [ ] **Step 1: Write the contract and the record.**
- [ ] **Step 2: Implement the store** like `JsonNotificationStore`: gate with 5s timeout, `LoadCore` swallowing a corrupt file into an empty list with a warning, atomic `.tmp` + `File.Move(overwrite)`, upsert by endpoint (refresh keys/label, keep the original `CreatedAt`).
- [ ] **Step 3: Write the tests** (scratch temp dir per test):
  - `Upsert_ThenList_RoundTrips`
  - `Upsert_SameEndpoint_UpdatesInsteadOfDuplicating`
  - `Remove_DeletesOnlyThatEndpoint`
  - `RemoveMany_ReportsHowManyExisted`
  - `CorruptFile_StartsEmpty_DoesNotThrow`
  - `ConcurrentWriters_LoseNoSubscriptions`
- [ ] **Step 4: Run**

Run: `dotnet test tests/Eling.Core.Tests --filter "FullyQualifiedName~JsonWebPushSubscriptionStoreTests"`
Expected: PASS.

### Task 2: Backend VAPID config, sender, dispatcher, endpoints

**Files:**
- Modify: `src/backend/Eling.Backend/Eling.Backend.csproj` (PackageReference WebPush)
- Create: `src/backend/Eling.Backend/Notifications/WebPushOptions.cs`
- Create: `src/backend/Eling.Backend/Notifications/WebPushSender.cs`
- Create: `src/backend/Eling.Backend/Notifications/WebPushDispatcher.cs`
- Create: `src/backend/Eling.Backend/Notifications/WebPushEndpoints.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs`
- Test: `tests/Eling.Backend.Tests/WebPushDispatcherTests.cs`
- Test: `tests/Eling.Backend.Tests/WebPushEndpointTests.cs`

**Interfaces:**
- Produces: `WebPushOptions(string Subject, string PublicKey, string PrivateKey)` + `static WebPushOptions Resolve(string directory, ILogger? logger = null)`, reading `ELING_WEB_PUSH_SUBJECT` / `ELING_WEB_PUSH_PUBLIC_KEY` / `ELING_WEB_PUSH_PRIVATE_KEY`, generating and persisting `web-push-vapid.json` when absent; `bool IsDisabled` for `ELING_WEB_PUSH_DISABLED`.
- Produces: `IWebPushSender { Task<WebPushSendResult> SendAsync(WebPushPayload payload, CancellationToken ct = default); }`, `WebPushSendResult(int Sent, int Failed, int Removed)`, `WebPushPayload(string Id, string Title, string Body, string? Link, string Level, string Source)`.
- Produces: `WebPushDispatcher(NotificationBroadcaster broadcaster, IWebPushSender sender, ILogger<WebPushDispatcher> logger)` with `Start()` / `Dispose()`; `internal static IReadOnlyList<ElingNotification> SelectNewAttention(IReadOnlyDictionary<string, DateTimeOffset?> previous, IReadOnlyList<ElingNotification> current)` for the pure decision.
- Produces endpoints: `GET /api/notifications/push/config`, `POST /api/notifications/push/subscribe`, `POST /api/notifications/push/unsubscribe`, `POST /api/notifications/push/test`.

- [ ] **Step 1: Add the WebPush package** (`dotnet add src/backend/Eling.Backend package WebPush --version 1.0.13`).
- [ ] **Step 2: Implement `WebPushOptions`** with env overrides and a persisted generated pair; never expose the private key.
- [ ] **Step 3: Implement `WebPushSender`** over `WebPushClient.SendNotificationAsync`, mapping 404/410 to removal and other errors to `failed`, always logging.
- [ ] **Step 4: Implement `WebPushDispatcher`** as a background consumer of `SubscribeAsync` with the seed-on-first-frame rule and the id/read-state map.
- [ ] **Step 5: Implement `WebPushEndpoints`** with validation (endpoint absolute http(s), p256dh/auth non-empty and bounded, max 500 subscriptions) and envelope results.
- [ ] **Task 5b: Wire DI** (store in every host; options/sender/dispatcher only in owner mode) and start the dispatcher beside the watchers.
- [ ] **Step 6: Write the backend tests** with fakes:
  - `Dispatcher_FirstSnapshot_SeedsWithoutPushing`
  - `Dispatcher_PushesNewUnreadEntry`
  - `Dispatcher_PushesOncePerId`
  - `Dispatcher_PushesAgainWhenReadAtIsCleared`
  - `Dispatcher_DoesNotPushActivityEntries`
  - `Sender_PrunesGoneSubscription_KeepsServerError` (unit over the store + a fake push client)
  - endpoint tests: `Config_ReturnsPublicKey_NeverPrivate`, `Subscribe_Upserts_And_ShowsInConfig`, `Subscribe_RejectsBadEndpoint`, `Unsubscribe_IsIdempotent`, `Test_SendsToEverySubscription`
- [ ] **Step 7: Run**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~WebPush"`
Expected: PASS.

### Task 3: Dashboard service worker, subscription module, panel UI

**Files:**
- Create: `src/frontend/Eling.Dashboard/public/sw.js`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/web-push.ts`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/web-push.test.ts`
- Modify: `src/frontend/Eling.Dashboard/src/components/notifications/notification-provider.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/components/notifications/notification-panel.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/components/notifications/notification-types.ts`

**Interfaces:**
- Produces: `PushConfig { enabled: boolean; publicKey: string | null; subject: string }`.
- Produces: `urlBase64ToUint8Array(base64: string): Uint8Array`, `registerPushServiceWorker(): Promise<ServiceWorkerRegistration | null>`, `getPushConfig(): Promise<PushConfig>`, `subscribeToPush(): Promise<PushResult>`, `unsubscribeFromPush(): Promise<boolean>`, `sendTestPush(): Promise<{ sent: number; failed: number; removed: number }>`, `type PushResult = { ok: true } | { ok: false; reason: "unsupported" | "denied" | "error" }`.
- Provider adds `pushEnabled`, `setPushEnabled(enabled)`, `sendTestPush`, `pushStatus`.
- localStorage key `eling.notifications.push`.

- [ ] **Step 1: `sw.js`** - push + notificationclick, skip when a dashboard client has focus.
- [ ] **Step 2: `web-push.ts`** - the module above, all browser APIs guarded (`"serviceWorker" in navigator`, `"PushManager" in window`, `Notification`).
- [ ] **Step 3: Provider** - load `pushEnabled` from localStorage on mount, expose the toggle + test actions, keep the existing SSE/toast logic untouched.
- [ ] **Step 4: Panel** - a "Browser push" section: switch, permission status line, Test button.
- [ ] **Step 5: Tests**:
  - `urlBase64ToUint8Array_DecodesUrlSafeBase64`
  - `subscribe_Granted_RegistersWorkerAndPostsSubscription`
  - `subscribe_Denied_DoesNotSubscribe`
  - `unsubscribe_PostsEndpoint`
- [ ] **Step 6: Run**

Run: `pnpm --filter eling-dashboard exec vitest run src/components/notifications` then `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: PASS.

### Task 4: Desktop native toast + settings

**Files:**
- Create: `src/desktop/Eling.Desktop/Services/INativeToastService.cs`
- Create: `src/desktop/Eling.Desktop/Services/WindowsBalloonToastService.cs`
- Modify: `src/desktop/Eling.Desktop/Services/DesktopSettingsStore.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/NotificationCenterViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/MainViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/MainWindow.axaml` + `.axaml.cs`
- Modify: `src/desktop/Eling.Desktop/Program.cs`
- Test: `tests/Eling.Desktop.Tests/NotificationCenterViewModelTests.cs`

**Interfaces:**
- Produces: `INativeToastService { bool IsSupported { get; } bool Show(string title, string message); }`.
- Produces: `WindowsBalloonToastService(ILogger<WindowsBalloonToastService>? logger = null)` implementing it (Windows only; hidden `Shell_NotifyIcon` icon + `NIF_INFO` balloon; `IsSupported` true only on Windows).
- Produces: `DesktopSettingsStore.GetOsToastEnabled() : bool` / `SetOsToastEnabled(bool)` persisted as `bool? OsToastEnabled`.
- Produces: `NotificationCenterViewModel` gains `bool IsWindowActive`, `bool OsToastEnabled`, `bool NativeToastSupported`, `ICommand TestNativeToastCommand`; constructor accepts `INativeToastService? nativeToasts = null, Func<bool>? isOsToastEnabled = null, Action<bool>? setOsToastEnabled = null`.
- Produces: `MainViewModel.IsWindowActive`.

- [ ] **Step 1: Settings** - field + accessors, following the existing try/catch + logger pattern.
- [ ] **Step 2: `INativeToastService` + `WindowsBalloonToastService`** - message-only window, hidden icon, balloon, dispose; every native call guarded, all catches log.
- [ ] **Step 3: View model** - gating in `ApplySnapshot`, toggle property, test command.
- [ ] **Step 4: Shell wiring** - `MainViewModel` resolves the service and passes delegates; `MainWindow` updates `IsWindowActive` on `Activated` / `Deactivated` / `WindowState`; flyout gets the checkbox + Test button; `Program.cs` registers the service.
- [ ] **Step 5: Tests**:
  - `ApplySnapshot_InactiveAndEnabled_ShowsNativeToast`
  - `ApplySnapshot_ActiveWindow_DoesNotShowNativeToast`
  - `ApplySnapshot_Disabled_DoesNotShowNativeToast`
  - `ApplySnapshot_ReadEntry_DoesNotShowNativeToast`
  - `TestNativeToastCommand_ShowsToast`
  - `OsToastEnabled_Set_Persists`
- [ ] **Step 6: Run**

Run: `dotnet test tests/Eling.Desktop.Tests --filter "FullyQualifiedName~NotificationCenter"`
Expected: PASS.

### Task 5: Wrap-up

- [ ] **Step 1: Lint/typecheck the dashboard** (`pnpm --filter eling-dashboard exec tsc --noEmit`, `pnpm lint:frontend`).
- [ ] **Step 2: Full lite verification** - filtered core/backend/desktop test runs.
- [ ] **Step 3: CHANGELOG entry.**
- [ ] **Step 4: `pwsh scripts/clean-bin.ps1`.**
- [ ] **Step 5: Commits** - one per layer, each with a commit lease, a temporary index containing only that layer's paths, released immediately after.

## Verification results (2026-12-16)

| Layer | Commit | Tests | Remaining |
|---|---|---|---|
| Docs (spec + plan) | `3fdd3b8` (earlier run of this task) | docs-only hook: nothing to run | - |
| Docs (CHANGELOG) | `e2d96c9` | docs-only hook: nothing to run | - |
| Core | `13a4eca` | `JsonWebPushSubscriptionStoreTests` 7/7, `WebPushSenderTests` 2/2; the hook's full core suite passed (1496 tests) | - |
| Backend | `fa26d1d` | `FullyQualifiedName~WebPush` 14/14; the hook's mapped API filter + convention tests passed | - |
| Frontend | `ac79960` | notification vitest 13/13; full `tsc --noEmit` and `eslint .` passed | - |
| Desktop | `1b87b74` | `NotificationCenterViewModelTests` 10/10; the full desktop suite passed (297 tests) | - |

### Deviations from the plan

- The WebPush package and the sender types (`WebPushOptions`, `WebPushSender`, `IWebPushSender`, `WebPushPayload`, `WebPushSendResult`) live in `Eling.Core.Notifications`, not `Eling.Backend`: a `.csproj` change under `Eling.Backend` forces the hook's whole API suite, and the Core tier is where the store already lives. The dispatcher and HTTP endpoints stay in `Eling.Backend`.
- The isolated temporary index was used for the docs commit only. For the C# layer commits it proved unsafe: the pre-commit hook's test processes inherit `GIT_INDEX_FILE`, so scratch-repo tests either wrote into the shared temporary index (corrupting it) or failed outright. Those commits went through the real index while holding the commit lease, after the shared index was clean.
- Web Push end-to-end (a real browser permission and push service) and the visible Windows toast cannot be verified in this headless session; the unit/integration tests above and the guarded implementations are the evidence.
