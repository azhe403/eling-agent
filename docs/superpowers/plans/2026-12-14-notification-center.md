# Notification Center (Dashboard + Desktop) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use subagent-driven-development (recommended) or executing-plans in this harness. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One durable, machine-shared notification feed with live SSE push to the dashboard and the Avalonia desktop app, history and read state, attention entries that resolve, and a topic→title activity hook.

**Architecture:** A JSON file store in the shared central agent directory (commit-lease pattern) is the single source of truth. A typed `NotificationBroadcaster` pushes full snapshots over `GET /api/events/notifications`; REST serves history and read state. `MemoryChangeBroadcaster.Notify` gains one hook that records every existing activity as a read `info` entry, while explicit call sites raise unread attention entries. The dashboard mounts one provider in the layout (display opt-in per browser); the desktop adds a stream, a view model and a header flyout.

**Tech Stack:** .NET 10 / ASP.NET Core minimal APIs, xUnit, Next.js 16 + React 19 + vitest, Avalonia 11 + ReactiveUI.

**Spec:** `docs/superpowers/specs/2026-12-14-notification-center-design.md`

## Global Constraints

- Every REST response rides the standard envelope `{ code, message, data }` (ApiEnvelopeMiddleware); SSE frames pass through raw as one-line JSON.
- List ordering is server-side, newest first by `createdAt` (`docs/sorting-standard.md`).
- The file watcher follows `docs/watcher-standard.md`: dirty flag + fixed-interval drain, clear-before-work, owner-only watcher, debounce.
- The store file is `notifications.json` in `CentralAgentDirectory.Resolve()`, guarded by a cross-process mutex and atomic temp-file + move writes.
- Cap 500 entries: evict oldest read first; never evict an unread entry while any read entry exists.
- Activity entries are born read (`ReadAt = CreatedAt`); attention entries are born unread. The badge counts unread entries, which is needs-attention only by construction.
- Dedupe: a publisher that passes `DedupeKey` upserts (keeps `Id`, refreshes `CreatedAt`, clears `ReadAt`) instead of appending.
- An attention entry resolves (marked read, message rewritten with the outcome) when its subject is decided or expires.
- Publishers are best-effort: a notification failure must never fail the action that raised it.
- No topic rename (lead decision, 2026-12-14). The topic→title map is the only display knowledge of topic names.
- Dashboard display is opt-in per browser (`localStorage` key `eling.notifications.enabled`, default off); the feed and badge are always recorded server-side. No browser Notification permission, no Web Push in v1.
- No OS toast on desktop in v1; the desktop push is an in-app toast + flyout + tray tooltip.
- Test-after-code is this workspace's standing preference: write the production code, then its tests, then run them (this overrides the TDD default step order).
- Verify the dashboard with `pnpm --filter eling-dashboard exec tsc --noEmit` and vitest; never `pnpm build` / `next build` while the dev server runs on 4427.
- Backend verification uses filtered `dotnet test`, never the full suite.
- Commits: take the commit lease before `git add`, stage only this task's paths (pathspec), never `--no-verify`, release the lease after the commit lands or the attempt fails.

## Review Focus

1. **Cross-process writes.** Dashboard owner, MCP hosts and the scheduler all write `notifications.json`; a lost update under a failed lock must be logged, never silently dropped. Pinned by `JsonNotificationStoreTests.ConcurrentWriters_LoseNoEntries`.
2. **Notification failure must not fail the action.** An approval must still be filed and an update check must still log when the store is unwritable. Pinned by `AttentionNotificationTests.Gate_StoreThrows_StillReturnsApproval`.
3. **Eviction order.** A burst of activity must never push out an unread approval while any read entry exists. Pinned by `JsonNotificationStoreTests.Cap_DropsOldestReadFirst_NeverUnreadWhileReadExists`.
4. **Opt-in gate.** No dashboard toast before the person enables notifications, while the badge and list still update. Pinned by `notification-provider.test.tsx` "no toast while disabled".
5. **Snapshot-on-reconnect.** Every SSE frame is a full snapshot, so a reconnect or a duplicate frame must be harmless and must not grow client state. Pinned by `NotificationEndpointTests.Sse_Reconnect_ResyncsFromFirstFrame`.

---

## File Structure

**Backend (Core)**
- `src/backend/Eling.Core/Notifications/ElingNotification.cs` — record, levels, draft, snapshot.
- `src/backend/Eling.Core/Notifications/INotificationStore.cs` — store + publisher contracts, null publisher.
- `src/backend/Eling.Core/Notifications/JsonNotificationStore.cs` — file store (mutex, atomic write, cap, dedupe, resolve).
- `src/backend/Eling.Core/Notifications/NotificationTopicTitles.cs` — topic→title map.

**Backend (host)**
- `src/backend/Eling.Backend/Notifications/NotificationBroadcaster.cs` — typed SSE pub/sub with snapshot-on-connect.
- `src/backend/Eling.Backend/Notifications/NotificationFileWatcher.cs` — disk changes → broadcaster.
- `src/backend/Eling.Backend/Notifications/NotificationEndpoints.cs` — REST surface.
- `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs` — SSE route + endpoint mapping + watcher start.
- `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs` — DI wiring.

**Dashboard**
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-types.ts`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-reducer.ts`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-provider.tsx`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-bell.tsx`
- `src/frontend/Eling.Dashboard/src/components/notifications/notification-panel.tsx`
- `src/frontend/Eling.Dashboard/src/app/dashboard/layout.tsx` (mount provider)
- `src/frontend/Eling.Dashboard/src/components/dashboard-header.tsx` (bell)

**Desktop**
- `src/desktop/Eling.Desktop/Models/ElingNotificationDto.cs`
- `src/desktop/Eling.Desktop/Services/NotificationStream.cs`
- `src/desktop/Eling.Desktop/ViewModels/NotificationCenterViewModel.cs`
- `src/desktop/Eling.Desktop/Views/MainWindow.axaml` + `.axaml.cs`
- `src/desktop/Eling.Desktop/App.axaml.cs` (DI)

---

### Task 1: Core contract + JsonNotificationStore

**Files:**
- Create: `src/backend/Eling.Core/Notifications/ElingNotification.cs`
- Create: `src/backend/Eling.Core/Notifications/INotificationStore.cs`
- Create: `src/backend/Eling.Core/Notifications/JsonNotificationStore.cs`
- Test: `tests/Eling.Core.Tests/JsonNotificationStoreTests.cs`

**Interfaces:**
- Produces: `ElingNotification(string Id, string Kind, string Level, string Title, string Message, string Source, string? Workspace, string? Link, string? TargetId, string? DedupeKey, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt)`; `NotificationDraft(...)` without `Id`, with optional `CreatedAt` and `ReadAt`; `NotificationSnapshot(IReadOnlyList<ElingNotification> Notifications, int Unread)`; `NotificationLevel.Info/Success/Warning/Error` constants.
- Produces: `INotificationStore { Task<NotificationSnapshot> ListAsync(int limit = 50, bool unreadOnly = false, CancellationToken ct = default); Task<ElingNotification> PublishAsync(NotificationDraft draft, CancellationToken ct = default); Task<bool> MarkReadAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default); Task MarkAllReadAsync(CancellationToken ct = default); Task ClearAsync(CancellationToken ct = default); Task<bool> ResolveAsync(string targetId, string message, CancellationToken ct = default); }`
- Produces: `INotificationPublisher { Task PublishAsync(NotificationDraft draft, CancellationToken ct = default); Task ResolveAsync(string targetId, string message, CancellationToken ct = default); }` and `NullNotificationPublisher.Instance`. `PublishActivity(string topic)` is added in Task 3.
- Produces: `JsonNotificationStore(string filePath, TimeProvider? time = null, ILogger<JsonNotificationStore>? logger = null)` implementing both interfaces; `public const int MaxEntries = 500`; mutex name `Global\eling-notifications`.
- Produces: `NotificationTopicTitles.TitleFor(string topic) : string`.

- [ ] **Step 1: Write the production contract** in `ElingNotification.cs` and `INotificationStore.cs` exactly as above. `NotificationDraft` carries `CreatedAt` optional (default now at publish time).
- [ ] **Step 2: Implement `JsonNotificationStore`** mirroring `JsonCommitLeaseStore`: static `Mutex` gate with a 5s timeout, `LoadCore` (JsonSerializer defaults, swallow unreadable file into an empty list with a warning), `SaveCore` (`.tmp` + `File.Move(overwrite)`), sorted reads newest first, ULID ids via `System.Ulid.NewUlid().ToString().ToLowerInvariant()`.
- [ ] **Step 3: Write the tests** in `tests/Eling.Core.Tests/JsonNotificationStoreTests.cs` (scratch temp dir per test, `TimeProvider` fake if the repo has one for Core tests):
  - `Publish_AppendsUnreadEntry_WithUlidId`
  - `List_IsNewestFirst_AndRespectsLimitAndUnreadOnly`
  - `Cap_DropsOldestReadFirst_NeverUnreadWhileReadExists` (publish 500 read activity entries + 1 unread attention, publish one more, assert the unread survives and the oldest read is gone)
  - `DedupeKey_UpsertsKeepingId_AndClearsRead`
  - `MarkRead_And_MarkAllRead_SetReadAt`
  - `Resolve_ByTargetId_RewritesMessage_AndMarksRead`
  - `Clear_EmptiesStore`
  - `CorruptFile_StartsEmpty_DoesNotThrow`
  - `ConcurrentWriters_LoseNoEntries` (20 tasks × 5 publishes across two store instances on the same file; final count 100)
- [ ] **Step 4: Run the tests**

Run: `dotnet test tests/Eling.Core.Tests --filter "FullyQualifiedName~JsonNotificationStoreTests"`
Expected: PASS.

- [ ] **Step 5: Update the design doc status** to `Approved (2026-12-14)` and commit this task's paths only.

## Task 2: Backend broadcaster, file watcher, SSE route, REST endpoints

**Files:**
- Create: `src/backend/Eling.Backend/Notifications/NotificationBroadcaster.cs`
- Create: `src/backend/Eling.Backend/Notifications/NotificationFileWatcher.cs`
- Create: `src/backend/Eling.Backend/Notifications/NotificationEndpoints.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs` (`MapSseEvents` + `Map()` + start the watcher)
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`
- Test: `tests/Eling.Backend.Tests/NotificationEndpointTests.cs`
- Test: `tests/Eling.Backend.Tests/NotificationFileWatcherTests.cs`

**Interfaces:**
- Consumes: Task 1's `INotificationStore`, `INotificationPublisher`, `NotificationSnapshot`, `JsonNotificationStore`.
- Produces: `NotificationBroadcaster(Func<CancellationToken, Task<NotificationSnapshot>> snapshotFactory, ILogger<NotificationBroadcaster> logger)` with `void Publish(NotificationSnapshot snapshot)`, `Task NotifyAsync(CancellationToken ct = default)`, `IAsyncEnumerable<NotificationSnapshot> SubscribeAsync(CancellationToken ct = default)` (first frame = current snapshot yielded from the enumerator, like `CommitLeaseBroadcaster`).
- Produces: `NotificationFileWatcher(MemoryChangeBroadcaster? unused is NOT taken; constructor takes NotificationBroadcaster broadcaster, string? directory = null, TimeSpan? interval = null, ILogger<NotificationFileWatcher>? logger = null)`; `public const string StoreFileName = "notifications.json"`.
- Produces REST (all under the envelope): `GET /api/notifications?limit=&unreadOnly=` → `NotificationSnapshot`; `POST /api/notifications/read` body `{ ids: string[] }` → snapshot; `POST /api/notifications/read-all` → snapshot; `DELETE /api/notifications` → 204.
- Produces SSE: `GET /api/events/notifications` → one-line JSON snapshots, camelCase, `WriteSseAsync` in `DashboardRoutes`.
- DI (owner and non-owner hosts): `JsonNotificationStore` singleton at `Path.Combine(CentralAgentDirectory.Resolve(), "notifications.json")`; `INotificationStore`/`INotificationPublisher` → it; owner mode additionally registers `NotificationBroadcaster` (store's change notifier) and `NotificationFileWatcher`.

- [ ] **Step 1: Implement the broadcaster** by copying the shape of `CommitLeaseBroadcaster.SubscribeAsync`: unbounded channel per subscriber, initial snapshot from the factory yielded directly, then channel frames, `finally` removes the subscriber.
- [ ] **Step 2: Implement the watcher** by copying `CommitLeaseFileWatcher`'s dirty-flag drain: FileSystemWatcher on the directory filtered to `notifications.json`, `Interlocked.Exchange(ref _dirty, 1)` on Created/Changed/Renamed, drain loop clears before `NotifyAsync`, watcher errors log and broadcast once as a fallback.
- [ ] **Step 3: Implement endpoints** in `NotificationEndpoints.MapNotificationEndpoints(this WebApplication app)` using the store; validate `limit` (1..500, default 50) and `ids` (non-empty, max 500).
- [ ] **Step 4: Wire** `app.MapGet("/api/events/notifications", ... WriteSseAsync(context, broadcaster.SubscribeAsync(ct), snapshot => JsonSerializer.Serialize(snapshot, SseJsonOptions), ct))` in `MapSseEvents`, `app.MapNotificationEndpoints()` in `Map`, and `app.Services.GetService<NotificationFileWatcher>()?.Start()` beside the other watchers.
- [ ] **Step 5: Write the tests** (`TestServer` host like `CommitLeaseEndpointTests`):
  - `Get_ReturnsEnvelope_NewestFirst`
  - `UnreadOnly_Filter_ReturnsOnlyUnread`
  - `Read_MarksIds_AndReturnsSnapshot`
  - `ReadAll_And_Clear_TransitionTheFeed`
  - `Sse_FirstFrameIsSnapshot_ThenFrameAfterMutation`
  - `Sse_Reconnect_ResyncsFromFirstFrame` (two connects; the second's first frame equals the current feed)
  - `Watcher_ExternalWrite_ReachesSubscriber` (write the file directly, expect a frame within 5s)
- [ ] **Step 6: Run the filtered tests**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~Notification"`
Expected: PASS.

## Task 3: Activity hook (topic→title map)

**Files:**
- Create: `src/backend/Eling.Core/Notifications/NotificationTopicTitles.cs`
- Modify: `src/backend/Eling.Core/Notifications/INotificationStore.cs`
- Modify: `src/backend/Eling.Core/Notifications/JsonNotificationStore.cs`
- Modify: `src/backend/Eling.Backend/MemoryChangeBroadcaster.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`
- Test: `tests/Eling.Backend.Tests/MemoryChangeBroadcasterNotificationTests.cs`

**Interfaces:**
- Consumes: `INotificationPublisher` from Task 1.
- Produces: `INotificationPublisher` gains `void PublishActivity(string topic)`; `JsonNotificationStore.PublishActivity` appends a read entry (`ReadAt = CreatedAt`) with `Kind = "activity_" + sanitized topic`, `Level = info`, `Source = "topic:" + topic`, `Title = NotificationTopicTitles.TitleFor(topic)`.
- Produces: `MemoryChangeBroadcaster(INotificationPublisher? notifications = null)`; every `Notify(topic)` fires `notifications?.PublishActivity(topic)` fire-and-forget, catching and logging every exception so a broken store never breaks SSE.
- Produces: `NotificationTopicTitles.TitleFor("dashboard"|"coordinator") = "Memory changed"`, `"codebase" = "Codebase index changed"`, `"runtimes" = "Runtime list changed"`, `"databases" = "Database registry changed"`, `"skills" = "Skill catalog changed"`, `"docs" = "Docs changed"`, `"audit:changes" = "Audit trail changed"`, `"audit:access" = "Audit access trail changed"`, `"commit-lease" = "Commit lease changed"`, default `$"Activity: {topic}"`.

- [ ] **Step 1: Implement the map** as a static dictionary with ordinal comparison and the default fallback.
- [ ] **Step 2: Extend `MemoryChangeBroadcaster`** with the optional publisher, and add `PublishActivity` to the publisher interface + `JsonNotificationStore` (the entry is born read: `ReadAt = CreatedAt = now`).
- [ ] **Step 3: Write the tests**:
  - `Notify_PublishesOneReadEntry_WithMappedTitle`
  - `Notify_Twice_AppendsTwoActivityEntries`
  - `PublisherThrows_DoesNotBreakSubscribers` (fake publisher throwing; assert the SSE subscriber still receives the topic)
- [ ] **Step 4: Run**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~MemoryChangeBroadcasterNotification"`
Expected: PASS.

## Task 4: Attention producers and resolution

**Files:**
- Modify: `src/backend/Eling.Core/Approval/ToolApprovalGate.cs`
- Modify: `src/backend/Eling.Backend/Apiker/ApikerEndpoints.cs`
- Modify: `src/backend/Eling.Backend/Updates/UpdateCheckerService.cs`
- Modify: `src/backend/Eling.Backend/Apiker/ApikerImportScheduler.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`
- Test: `tests/Eling.Backend.Tests/AttentionNotificationTests.cs`

**Interfaces:**
- Consumes: `INotificationPublisher` and `ResolveAsync(targetId, message)` from Task 1.
- Produces: `ToolApprovalGate(IToolApprovalStore store, TimeProvider time, INotificationPublisher? notifications = null, TimeSpan? poll = null)`; on filing: `Kind = "approval_pending"`, `Level = warning`, `TargetId = request.Id`, `Link = "/dashboard/approvals"`, `Source = "tool-approval"`, dedupe key `approval_pending:{request.Id}`; on approved/denied/expired: resolve with the outcome message.
- Produces: Apiker approval publish at run-request creation (`Source = "apiker"`, `Link = "/dashboard/apiker"`, `TargetId` = approval id) and resolve on approve/deny.
- Produces: `UpdateCheckerService` upserts `DedupeKey = "update_available"`, `Level = info`, `Title = "Update available"`; `ApikerImportScheduler` upserts `DedupeKey = $"apiker_refresh_failed:{spec.Id}"`, `Level = error`.

- [ ] **Step 1: Wire the gate** (publish after `Create`, resolve in the three outcome branches; all calls in try/catch-log so the approval flow never fails).
- [ ] **Step 2: Wire the Apiker producer/resolution** at the endpoints that already create/decide the request.
- [ ] **Step 3: Wire update and Apiker scheduler upserts.**
- [ ] **Step 4: Write the tests** with a recording fake publisher:
  - `Gate_PublishesPendingEntry_WithTargetIdAndLink`
  - `Gate_Approval_ResolvesEntry`
  - `Gate_Denial_ResolvesEntry`
  - `Gate_Expiry_ResolvesEntry`
  - `Gate_StoreThrows_StillReturnsApproval`
  - `UpdateAvailable_UpsertsSingleEntry`
  - `ApikerRefreshFailure_UpsertsPerSpec`
- [ ] **Step 5: Run**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~AttentionNotification"`
Expected: PASS.

## Task 5: Dashboard provider, bell, panel, toast (opt-in)

**Files:**
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/notification-types.ts`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/notification-reducer.ts`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/notification-provider.tsx`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/notification-bell.tsx`
- Create: `src/frontend/Eling.Dashboard/src/components/notifications/notification-panel.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/layout.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/components/dashboard-header.tsx`
- Test: `src/frontend/Eling.Dashboard/src/components/notifications/notification-reducer.test.ts`
- Test: `src/frontend/Eling.Dashboard/src/components/notifications/notification-provider.test.tsx`

**Interfaces:**
- Produces: `ElingNotification` and `NotificationSnapshot` TS types mirroring the backend wire (camelCase).
- Produces: `notificationReducer(state, action)` with actions `{type:"snapshot", snapshot}` | `{type:"markRead", ids}` | `{type:"markAllRead"}` | `{type:"clear"}` | `{type:"setDisplayEnabled", enabled}`; state `{ snapshot: NotificationSnapshot; displayEnabled: boolean }`.
- Produces: `NotificationProvider` (client component) and `useNotifications()` returning `{ snapshot, displayEnabled, setDisplayEnabled, markRead, markAllRead, clear, panelOpen, setPanelOpen }`.
- Consumes: `apiFetch` from `@/lib/api`; EventSource `/api/events/notifications`; localStorage key `eling.notifications.enabled`.

- [ ] **Step 1: Types + reducer** (pure, no React).
- [ ] **Step 2: Provider**: load history with `apiFetch<NotificationSnapshot>("/api/notifications?limit=50")` on mount, subscribe with one EventSource, persist the display flag, render the toast stack only when `displayEnabled`.
- [ ] **Step 3: Bell + panel**: bell in `DashboardHeader` children slot with unread badge; panel as a `Popover`/`Sheet` listing entries (level dot, title, message, relative time), filter chips (All / Needs attention / per source), unread-only toggle, Mark all read, Clear all, Enable notifications switch; clicking an entry marks it read and navigates to its `Link`.
- [ ] **Step 4: Mount `NotificationProvider`** in `app/dashboard/layout.tsx` around `{children}`.
- [ ] **Step 5: Write the tests**:
  - reducer: `snapshot_ReplacesState_AndCarriesServerUnread`; `markRead_MarksOptimistically`; `setDisplayEnabled_Persists`.
  - provider (fake EventSource): `no_toast_while_disabled`; `toast_appears_after_enabling`; `frame_UpdatesBadge_EvenWhenDisabled`.
- [ ] **Step 6: Run**

Run: `pnpm --filter eling-dashboard exec vitest run src/components/notifications`
Expected: PASS. Then `pnpm --filter eling-dashboard exec tsc --noEmit`.

## Task 6: Desktop stream, view model, header flyout

**Files:**
- Create: `src/desktop/Eling.Desktop/Models/ElingNotificationDto.cs`
- Create: `src/desktop/Eling.Desktop/Services/NotificationStream.cs`
- Create: `src/desktop/Eling.Desktop/ViewModels/NotificationCenterViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/MainViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/MainWindow.axaml` + `.axaml.cs`
- Modify: `src/desktop/Eling.Desktop/App.axaml.cs`
- Test: `tests/Eling.Desktop.Tests/NotificationCenterViewModelTests.cs`

**Interfaces:**
- Produces: `NotificationStream(string baseUrl, ILogger<NotificationStream> logger)` wrapping `SseStream(baseUrl, "api/events/notifications", logger)`; `event Action<NotificationSnapshotDto>? SnapshotReceived`; `Start/Stop/Dispose`.
- Produces: `NotificationCenterViewModel` deriving from `ViewModelBase` (ReactiveObject is required by the desktop convention test): `ObservableCollection<ElingNotificationDto> Notifications`, `int UnreadCount`, `bool HasUnread`, commands `MarkReadCommand(string id)`, `MarkAllReadCommand`, `ClearCommand`, `ApplySnapshot(NotificationSnapshotDto)`, `Dispose()`.
- Consumes: `ElingApiClient` for `POST /api/notifications/read`, `POST /api/notifications/read-all`, `DELETE /api/notifications`.

- [ ] **Step 1: DTO + stream** (camelCase-insensitive JSON; malformed frame → warn, never tear down).
- [ ] **Step 2: View model** with snapshot apply (replace the collection by id), unread count from the server snapshot, and REST commands that rely on the SSE frame for the authoritative refresh.
- [ ] **Step 3: UI**: bell button with badge and a flyout list in the MainWindow header; in-app toast overlay on a new unread attention entry; tray tooltip text includes the unread count.
- [ ] **Step 4: DI + wiring** in `App.axaml.cs`/`MainViewModel`: stream started with the SSE client, disposed in `Dispose()`.
- [ ] **Step 5: Write the tests**:
  - `ApplySnapshot_ReplacesList_AndSetsUnread`
  - `ApplySnapshot_DedupesById`
  - `MarkRead_CallsApi_WithId`
  - `Dispose_StopsStream`
- [ ] **Step 6: Run**

Run: `dotnet test tests/Eling.Desktop.Tests --filter "FullyQualifiedName~NotificationCenter"`
Expected: PASS.

## Task 7: End-to-end verification

- [ ] **Step 1: Backend lite suite**

Run: `dotnet test tests/Eling.Core.Tests --filter "FullyQualifiedName~Notification"` and `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~Notification|FullyQualifiedName~MemoryChangeBroadcasterNotification"`
Expected: PASS.

- [ ] **Step 2: Dashboard checks**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit` and `pnpm --filter eling-dashboard exec vitest run src/components/notifications`
Expected: PASS (never `pnpm build` while 4427 runs).

- [ ] **Step 3: Desktop check**

Run: `dotnet test tests/Eling.Desktop.Tests --filter "FullyQualifiedName~NotificationCenter"`
Expected: PASS.

- [ ] **Step 4: Live check on the dev servers** (4417 backend, 4427 dashboard): open the dashboard, confirm the bell renders on every page, enable notifications, trigger a memory save via an MCP tool, and confirm the activity entry appears in the panel and a toast appears only after enabling. Confirm the desktop app shows the same entries.

- [ ] **Step 5: Cleanup**: no leftover `notifications.json.tmp`, no watcher exceptions in the backend log (`eling_log_read` with `contains=Notification`).
