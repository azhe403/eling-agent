# Desktop Codebase Explorer Design

- **Date:** 2026-12-13
- **Status:** Draft (awaiting user approval)
- **Target Projects:** Eling.Desktop (`src/desktop/Eling.Desktop`), Eling.Desktop.Tests
- **Reference:** dashboard page `src/frontend/Eling.Dashboard/src/app/dashboard/codebase/`
- **Backlog slice:** #18 "Codebase search + file viewer" in `docs/superpowers/plans/2026-12-10-dashboard-desktop-parity-backlog.md`

## 1. Overview & Why

The dashboard's Codebase page is the reference implementation: workspace-scoped
search over the codebase FTS index, three match scopes (content / path / file),
search tabs, a file viewer (indexed chunks and the whole file from disk), status
tiles, and an incremental/full rebuild watched over SSE. The desktop has no
codebase surface at all - the Workspaces page's "Codebase" button just opens the
dashboard URL in a browser (`FoldersViewModel.OpenCodebaseInBrowser`). The
desktop is the intended primary client, and codebase search is a daily-use
surface, so the browser round-trip is the gap this closes.

## 2. Scope

### In scope (target = parity with the dashboard page)

- Workspace scope selection using the shared workspace tree (select all, only
  one, toggle roots), including the flat/repo/folder shape and shared expansion.
- Status tiles: Files, Chunks, Last indexed, plus the scope line and watcher
  on/off.
- Search: content / path / file match scopes, 500 ms debounce, Enter searches
  immediately, empty box shows recently indexed files.
- Results: content hits (path, line range, score, snippet, workspace badge when
  more than one workspace is in scope) and file rows (path, chunk count,
  indexed time).
- File viewer: indexed chunks tab (chunk rail, previous/next) and full-file tab
  read from disk, with `ok | notFound | tooLarge | binary | unreadable` states.
- Rebuild: incremental or full, progress report (start snapshot, SSE progress,
  2 s poll fallback), re-attach to an in-flight job after a restart.
- Live refresh on the `codebase` and `runtimes` SSE topics.
- Search tabs with per-tab query/scope/selection, result-limit ladder.
- UI-state persistence in `desktop-settings.json` (the desktop's answer to the
  dashboard's URL/localStorage state).

### Out of scope / non-goals

- Editing files from the explorer. The dashboard viewer is read-only; so is this.
- Backend or indexing changes. The endpoints already cover the page.
- A web view of the dashboard (standing user decision: native Avalonia only).
- URL-shareable state (there is no URL in a desktop app).

### Anti-goals

- Regressing the existing Workspaces page or memory tree.
- Blocking the UI thread on index or disk reads.
- Duplicating SSE reconnect logic (see 5.5).

## 3. Current State (verified)

Dashboard: `CodebaseList.tsx` orchestrates `useCodebaseSearch` (tabs, query,
scope, stale-response guard, limit), `useCodebaseRebuild` (job snapshot, SSE,
polling, job re-attach via `localStorage`), `useCodebaseUrlState` (URL
persistence), `FileDetailDialog`/`FileDetailPanel` (viewer), `SearchTabsBar`
and `SearchStatsRibbon`. `scope.ts` owns the URL builders shared by search,
status and rebuild.

Backend endpoints (all verified in `src/backend/Eling.Backend`):

- `GET /api/codebase/status?scope=|project[]` -> `{ scope, projectCount, roots,
  files, chunks, lastIndexedAt, watcherActive, dbPath }`.
- `GET /api/codebase/search?q&limit&search=content|path|file&scope=|project[]`
  -> `{ query, limit, scope, mode: top|files|search, results, stats { tookMs,
  hits, totalHits, files, chunks, workspaces, workspacesWithHits } }`. Empty
  `q` is top mode; `limit` defaults to 20 (1..20000).
- `POST /api/codebase/rebuild-index?full&scope=|project[]` -> 202 with a
  `CodebaseRebuildProgress` snapshot `{ jobId, scope, full, isRunning, done,
  total, skippedRoots, currentProject, results[], error }`.
- `GET /api/codebase/rebuild-index/{jobId}` -> the same snapshot.
- `GET /api/codebase/file?path&project[]` -> `{ projectRoot, path, size,
  lastIndexedAt, chunks[{ startLine, endLine, content }] }`.
- `GET /api/codebase/file/content?path&project` (project required) -> `{
  projectRoot, path, status, size, content }`.
- SSE `/api/events/codebase-rebuild` carries JSON progress snapshots; the
  memories SSE stream carries the `codebase` and `runtimes` topics.

Desktop: `MainWindow.axaml` has four sections only (Chat, Workspaces,
Memories, Settings); `Views/` has no codebase view; `ElingApiClient` has no
codebase search/status/rebuild-job/file methods (only the reindex + statuses
used by Workspaces). Primitives already present and reused: `MemoryWorkspaceNode`
+ `MemoryWorkspaceTree` + `WorkspaceTreeMapper` + `WorkspaceExpansionState`,
`BackendResilience`, `SseClient` (memories stream), `DesktopSettingsStore`,
and the `ReactiveCommand`/`RaiseAndSetIfChanged` VM pattern.

## 4. Approaches Considered

- **A. Full native port in one delivery.** Everything at once (tabs, limit,
  viewer modes, persistence, rebuild). Most complete, but nothing is usable or
  reviewable until the whole page exists, and the UI shape is frozen before the
  search loop has been tried.
- **B. Phased native port - core loop first, then refinements (chosen).** The
  user asked to always do item 1 first, so phase 1 is the working loop (scope +
  status + search + results + viewer + rebuild + live refresh), then tabs,
  limit ladder and persistence. Each phase ships usable value and the next
  builds on a proven UI.
- **C. Keep the browser deep link.** Cheapest, but it is exactly the gap being
  closed and conflicts with the standing native-client direction. Rejected.

## 5. Architecture

### 5.1 Navigation and shell

- `MainWindow.axaml` gains a fifth nav button "Codebase" between Workspaces
  and Memories (dashboard order), with a `CodebasePanel` beside the existing
  named panels.
- `MainViewModel` gains `IsCodebaseActive` and `ActiveSectionTitle` handles
  `"codebase"`.
- `MainWindow.axaml.cs` `ShowOnly` includes the new panel and calls
  `CodebaseViewModel.LoadAsync` when it becomes visible (same pattern as
  Folders/Settings).

### 5.2 Files

- `Views/CodebaseView.axaml` + `.axaml.cs` (focus/Enter/Escape, double-tap open).
- `ViewModels/CodebaseViewModel.cs` - page orchestrator.
- `ViewModels/CodebaseFileViewModel.cs` - viewer (chunks, selected chunk, full
  content, load state).
- `ViewModels/WorkspaceTreeController.cs` - the tree/selection/expansion logic
  extracted from `MainViewModel`. Each page owns its own controller instance:
  the class is shared, and the only shared state is the server-persisted
  `WorkspaceExpansionState`; selection and group mode stay per page (Memories
  keeps `MemoryUiState`, Codebase gets `CodebaseUiState`). Toggling a root in
  Codebase therefore never mutates the memory page's live selection.
- `Models/CodebaseDtos.cs`, `Models/CodebaseFileDtos.cs`,
  `Models/CodebaseRebuildDtos.cs` - status, search response/hit/file result,
  rebuild progress + project result, file detail, file content (split into
  small DTO groups per the repo's multi-type file convention).
- `Services/SseStream.cs` - the reconnecting stream loop, extracted from
  `SseClient`; `SseClient` becomes its memories-stream adapter and a new
  `Services/CodebaseRebuildStream.cs` parses the rebuild stream.
- `Services/ElingApiClient.cs` - the six codebase methods below.
- `Services/DesktopSettingsStore.cs` - `CodebaseUiState` (phase 2).

### 5.3 API client additions

```csharp
Task<CodebaseStatusDto?> GetCodebaseStatusAsync(string[]? projectRoots, CancellationToken ct = default);
Task<CodebaseSearchResponseDto?> SearchCodebaseAsync(string? query, string searchScope, int limit, string[]? projectRoots, CancellationToken ct = default);
Task<CodebaseRebuildProgressDto?> StartCodebaseRebuildAsync(string[]? projectRoots, bool full, CancellationToken ct = default);
Task<CodebaseRebuildProgressDto?> GetCodebaseRebuildAsync(string jobId, CancellationToken ct = default);
Task<CodebaseFileDetailDto?> GetCodebaseFileChunksAsync(string path, string projectRoot, CancellationToken ct = default);
Task<CodebaseFileContentDto?> GetCodebaseFileContentAsync(string path, string projectRoot, CancellationToken ct = default);
```

URLs mirror the dashboard's `scope.ts`: an empty root list sends `scope=all`,
otherwise repeated `project=` params; search adds `q`, `limit` and `search`
only when not the content default; rebuild adds `full`. Both file calls name
exactly one project - the clicked result row's `projectRoot` - so a file with
the same relative path in another workspace can never be shown under the wrong
header. DTOs use `System.Text.Json` camelCase binding with nullable fields,
following existing `Models/*Dto.cs` style.

### 5.4 ViewModel state (phase 1)

- Workspace tree: `WorkspaceTreeController` exposes rows, the visible node
  list, selection aggregates and commands; it reads and writes the shared
  expansion store exactly like the memory page.
- Status: `StatusDto`, `StatusLoading`, `StatusError`.
- Search: `Query`, `SearchScope` (content/path/file), `Limit` (default 20),
  `ContentResults`, `FileResults`, `Stats`, `Searching`, `SearchError`,
  `LatestQuery` (the query the current rows belong to).
- Rebuild: `RebuildMode`, `RebuildProgress`, `Rebuilding`.
- Viewer: `SelectedFile`, `CodebaseFileViewModel`.
- Commands: `RefreshStatusCommand`, `SearchCommand`, `ApplyScopeCommand`,
  `OpenFileCommand`, `CloseFileCommand`, `RebuildCommand`,
  `SetRebuildModeCommand`, `SelectChunkCommand`, `PrevChunkCommand`,
  `NextChunkCommand`.
- A monotonic `_searchSeq` guards results: only the latest request may write
  (dashboard's `searchSeq`). Debounce with a 500 ms `DispatcherTimer`; a scope
  change searches immediately. All observable writes happen on the UI thread.

### 5.5 SSE

`SseClient` already handles `codebase` and `runtimes` topics; `MainViewModel`
raises `OnWorkspaceRefreshRequested`, which `MainWindow` wires to Folders and
will wire to Codebase (refresh status and re-run the last query silently).

The rebuild progress stream is separate (`/api/events/codebase-rebuild`, JSON
frames). The reconnect loop in `SseClient` carries hard-won subtlety
(`ValueTask<bool>` binding, retry budget, status events), so it is extracted
into `SseStream` rather than copied. `SseClient` keeps its public events and
topic mapping on top of `SseStream`; `CodebaseRebuildStream` deserializes each
frame into `CodebaseRebuildProgressDto` and raises `ProgressChanged`. While a
job is running the VM also polls the status endpoint every 2 s (the dashboard's
fallback for dropped terminal frames), and stops when `isRunning` is false.

Re-attach: the running job id is persisted in `desktop-settings.json`; on view
load the VM fetches the snapshot by id, keeps the progress card, and clears the
pointer when the job is finished or unknown.

### 5.6 Persistence (phase 2)

`SettingsDocument` gains a tab-aware `CodebaseUiState(Tabs[], ActiveTabId,
Limit, RebuildJobId)` where each tab is `(Id, Query, SearchScope, AllSelected,
SelectedRoots)`. The page-level workspace tree rebinds to the active tab's
selection, mirroring the dashboard. Unlike the memory page, the query is
restored because a search tab is an explicit saved context the user chose, not
a transient filter; a fresh tab still starts empty. `RebuildJobId` lives at the
page level (one rebuild at a time).

### 5.7 Tests

- `CodebaseViewModelTests`: status/search/rebuild URL params per selection and
  scope; stale search response is dropped; error keeps the last rows; rebuild
  start -> poll -> finished; re-attach from settings.
- `CodebaseFileViewModelTests`: chunks load; content status mapping for all
  five statuses; close clears state.
- `SseStreamTests`: data frames dispatched, reconnect after a closed stream,
  cancellation stops the loop (stub `HttpMessageHandler`, as in
  `WorkspaceViewModelTests`).
- `WorkspaceTreeControllerTests`: selection/expansion behavior preserved when
  memory page tests run against the extracted controller.

Verification: `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` and
`dotnet test tests/Eling.Desktop.Tests` built with `-o` into a temp folder (the
shared `.bin` is not touched), then run the app.

## 6. Implementation Phases

| # | Phase | Contents | Verification |
|---|-------|----------|--------------|
| 1 | Core loop | nav + panel, DTOs + API client, `CodebaseViewModel`, `CodebaseFileViewModel`, `CodebaseView`, status tiles, search (3 scopes, debounce/Enter), results + top files, chunks/full viewer, rebuild (start/progress/poll), SSE refresh | build, `dotnet test`, run the app |
| 2 | Workspace | search tabs (per-tab query/scope/selection/stats), limit ladder, settings persistence, rebuild re-attach after restart, 5 s health probe while an error shows, and the Workspaces page "Codebase" button navigating to the native page with that workspace preselected instead of opening a browser | build, tests, run |
| 3 | Polish | keyboard shortcuts, empty/error states, per-tab stats, workspace badges, final parity pass against the dashboard checklist | build, tests, run |

## 7. Risks & Open Questions

- **Tree extraction:** moving the memory tree logic into
  `WorkspaceTreeController` touches a working page. Mitigation: extract
  behavior-preserving, run the existing memory tests before adding the
  codebase consumer. If it destabilizes, duplicate the small controller in
  `CodebaseViewModel` and keep the extraction as a later cleanup.
- **Large file rendering:** whole-file content can be large; use a
  `SelectableTextBlock` inside a `ScrollViewer` and rely on the backend's size
  cap and status states rather than truncating client-side.
- **SSE JSON frames:** `SseStream` must hand raw data to its consumer; the
  memories adapter keeps the current topic mapping so its behavior does not
  change.
- **No UI thread in tests:** the existing suite is VM-only with an injected
  dispatcher hook (`ChatViewModel`); `CodebaseViewModel` follows the same
  pattern so tests run without a window.
- **Phase-2 persistence:** `desktop-settings.json` is shared by all desktop
  features; the new record must be optional so existing files still parse.

## 8. Implementation Status (2026-12-13)

Phase 1 (core loop) implemented and verified:

- `Codebase` nav section + panel in `MainWindow`; `CodebaseView`/`CodebaseViewModel`/`CodebaseFileViewModel`; six codebase methods on `ElingApiClient`; DTOs in `Models/CodebaseDtos.cs` + `Models/CodebaseResultRow.cs`.
- Status tiles + scope line, 3 search scopes (500 ms debounce, Enter immediate, stale-answer guard), results and top-files listing, chunks/full-file viewer, rebuild (incremental/full) with progress over `/api/events/codebase-rebuild` plus 2 s poll fallback, and `codebase`/`runtimes` SSE refresh.
- `SseStream` extracted from `SseClient`; `CodebaseRebuildStream` added.
- Tests: `dotnet test tests/Eling.Desktop.Tests` -> 142 passed (new: `CodebaseViewModelTests`, `CodebaseFileViewModelTests`, `SseStreamTests`). Build succeeded; app launched and ran without warnings in `desktop.log`.
- Verified against the running dev backend: envelope `{code,message,data}` and the `top`/`files`/`search` row shapes match the DTOs.

Deviations:

- **`WorkspaceTreeController` was not extracted.** The tree logic is duplicated inside `CodebaseViewModel` (the fallback already allowed in section 7); the memory page is untouched. Revisit as a cleanup once the codebase page is stable.
- Phase 2 (search tabs, limit ladder, settings persistence, rebuild re-attach, Workspaces "Codebase" button rewire) and phase 3 (polish) are not implemented yet.
- No automated test yet for the rebuild flow (start snapshot -> progress -> poll); it was exercised manually only through the live stream at startup.

### Phase 2 (2026-12-13)

Implemented:

- **Search tabs:** `Models/CodebaseSearchTab.cs` (per-tab query, match scope, workspace selection, stats, active flag), a tab bar with add/close/activate in `CodebaseView.axaml`; the page's query, scope and tree selection follow the active tab.
- **Limit ladder:** the dashboard's 1-2-5 geometric ladder ported verbatim (`BuildLimitLadder`, capped at 20000), rendered as a `ComboBox` and sent as `limit` on the next search.
- **Persistence:** `DesktopSettingsStore.CodebaseUiState` (limit, active tab, rebuild job id, every tab) is saved on tab/query/scope/selection/limit changes and restored on startup; the saved tab selection is applied once after the workspace rows load.
- **Rebuild re-attach:** the running job id survives a restart and is fetched again on load, with the SSE stream and 2 s polling resumed.
- **Health probe:** while a status or search error shows, a 5 s probe retries and stops itself on the first success.
- **Workspaces button rewire:** `FoldersViewModel.OpenCodebaseRequested` replaces the browser deep link; `MainWindow` switches to the Codebase section and `CodebaseViewModel.FocusWorkspace` selects that root.

Verification: `dotnet test tests/Eling.Desktop.Tests` -> 146 passed (new: tab switching, limit ladder + URL, the Workspaces rewire, `CodebaseUiState` round-trip). Build succeeded and the app ran with no warnings or errors in `desktop.log` for the new process.

Still open: phase 3 polish, an automated rebuild-flow test, and the `WorkspaceTreeController` extraction.
