# SQL workspace with server-side files and realtime sync

## 1. Intent

The Databases page currently offers a bare `<textarea rows={4}>` in `SqlEditor.tsx`, one global `sql` string in `Databases.tsx`, and a fixed `LIMIT 100` injected by a regex. The user wants a real SQL client experience: a workspace where arbitrary queries can be written, run, and inspected, with autocomplete, a user-controlled row limit, server-side named files that auto-save, and live propagation when another browser opens the same file.

## 2. Goals

- A SQL workspace with multiple independent query tabs, each with its own SQL text, connection, database, limit and result.
- Opening a table from the explorer creates a query tab prefilled with `SELECT * FROM <table>`; the tab stays editable and is not bound to that table. The row limit is injected only when the query runs, never written into the saved SQL.
- Autocomplete sourced from the live schema of the selected connection/database, plus SQL keywords, an automatic alias generator with collision handling, and JOIN recommendations derived from foreign keys.
- A row-limit dropdown reusing the Data tab's `BROWSE_LIMIT_OPTIONS` (`50, 100, 250, 500, 1000`, default `100`). A SELECT without an explicit bound gets `LIMIT <dropdown>` appended and the same value sent as `maxRows`.
- Named SQL files stored server-side in one shared store, auto-saved with a short debounce.
- SSE propagation to every browser with the same file open. Conflicts use last-write-wins with a recovery banner; no CRDT in v1.

## 3. Non-goals and anti-goals

- No multi-statement execution. One Run executes one statement; the existing `/mutate` and `/query` classification stays authoritative.
- No true concurrent character-level collaboration, shared cursors, or Yjs/CRDT.
- No server-side query history, no saved-result sharing, no query scheduling.
- No backend storage of credentials or query results; result rows stay in browser memory.
- Anti-goal: a dropdown change must never re-run a mutation. Changing the limit applies to the next Run (see 6.5).

## 4. Constraints

- Dashboard is a Next.js static export (`output: "export"`). Monaco cannot be server-rendered; it must be dynamically imported with `ssr: false` and self-hosted (no CDN) so the tool works offline.
- Monorepo pre-commit hook refuses a commit touching more than one layer. Implementation must be split into separate core, backend and frontend commits.
- All artifacts in this workspace are English: docs, code comments, UI copy, test names.
- HTTP responses use the `{ code, message, data }` envelope from `ApiEnvelopeMiddleware`.
- SSE endpoints are mapped on the dashboard owner only (`isOwnerMode`). Peers relay mutations through `/api/coordinator/notify-change` with a reason, as the commit-lease channel does.
- Machine-global state lives under `CentralAgentDirectory.Resolve()`; file writes use atomic temp-then-move plus a named cross-process lock (`CacheFileLock`), following `JsonWorkspaceRegistry` and `WorkspaceExpansionStore`.
- Published single-file binary is 59.4 MB with `EnableCompressionInSingleFile=true`. Monaco self-hosted adds roughly 1.0-1.3 MB compressed; `monaco-sql-languages`/`dt-sql-parser` are deliberately not used.

## 5. Approaches considered

### Editor
- **A. Enhanced textarea.** Dropdown of schema names plus keyword list, no Monaco. Almost zero size, but does not address the "very minimalistic" complaint: no syntax highlight, no indentation, no multi-line comfort. Rejected.
- **B. Self-hosted Monaco + custom completion provider. Chosen.** Core editor plus SQL grammar (~1.0-1.3 MB compressed); suggestions come from `useSchema`, which already exposes table, column, type, PK and FK data via `connSchemasRef`/`dbSchemasRef`. Context is decided by light heuristics, not a parser. No new runtime dependency.
- **C. Monaco + `monaco-sql-languages` + `dt-sql-parser`.** True grammar-aware suggestions, but roughly +0.6 MB gzip per dialect (`dt-sql-parser` is 15.04 MB JS uncompressed across dialects) and per-connection dialect selection. Deferred to a later stage if heuristic suggestions prove insufficient.

### Conflict model
- **Last-write-wins + banner. Chosen by the user.** One server version with a monotonically increasing version number. Broadcast every save; when a receiver has unsaved local edits, show a banner offering "Load remote" or "Keep mine". No new dependencies; reuses the existing broadcaster/SSE pattern.
- **CRDT (Yjs + y-monaco).** Merges simultaneous typing without loss and supports shared cursors, at the cost of new dependencies, a different relay, larger bundle and substantially more test surface. Not requested; may be adopted later without changing the file-store contract.

## 6. Design

### 6.1 Frontend workspace

The SQL editor stays on the Databases page; no new route or standalone page is added. It occupies the existing `rightTab === "sql"` pane in `Databases.tsx` (the right-hand area that already switches between `data`, `schema` and `sql`), so the connection tree remains visible beside it. New files follow the existing one-hook-per-file and shadcn conventions under `src/frontend/Eling.Dashboard/src/app/dashboard/databases/`.

- A query tab model: `{ id, name, sql, connectionId, database, limit, result, dirty, version, source }`, where `source` is `"table"` for a tab opened from the explorer and `"new"` for a standalone query.
- A `"table"` tab fixes its database to the table's and shows no database selector; a `"new"` tab shows the database selector. `source` is persisted in the SQL file row so the behavior survives a reload. Tabs are independent and persist through the shared persisted-state convention (URL + localStorage) for view state; the SQL content itself is server-owned (6.4).
- A **New SQL** button next to **New connection** in the Databases page header creates a standalone query file and opens it as a **top-level explorer tab** (`DbTab.kind = "sql-query"`, carrying `sqlFileId`), not as a sub-tab inside another tab. Those explorer tabs appear in the shared tab strip alongside table tabs and switch the pane to SQL when activated. A standalone SQL tab hides the Data/Schema/SQL/DDL pane switcher and the inner query tab strip entirely: the top-level tab already identifies it, so the pane opens straight into the editor and toolbar. SQL sub-tabs are scoped to the active top-level tab: a table tab shows only query files whose `source` is `"table"` with that connection and database, and a standalone SQL tab shows only its own `sqlFileId`. They are not shared across top-level tabs. The pane's inner "New SQL query" button creates a new query in the current tab's scope. This entry point lives at the SQL workspace level and does not require any table to be selected: it creates an empty server file and opens it. Selecting a table in the explorer's context menu is only a shortcut that creates a tab prefilled with `SELECT * FROM <quoted table>`; the dropdown value is appended at Run time by `withAutoLimit`, not stored in the file.
- Header: connection picker, database picker, and the Limit dropdown. Editor: Monaco with syntax highlight, bracket/quote matching, folding and find. Run button plus Ctrl/Cmd+Enter. Result grid below, reusing the table styles, with the cache badge the current `SqlEditor` already shows.
- There is **no Save button** in the SQL editor toolbar, because every file auto-saves. The toolbar only shows a small save-status indicator (Saved / Saving / Unsaved-retrying); rename and delete live in the tab, not as save controls.
- Monaco integration: `loader.config({ monaco })` against the locally installed package, wrapped in a client component loaded through `next/dynamic({ ssr: false })`.

### 6.2 Autocomplete

One `registerCompletionItemProvider` for language `sql`. The provider is deliberately thin: it POSTs the text before the cursor to `POST /api/databases/{id}/completions`, which builds suggestions on the server from `IDatabaseReadService.GetSchemaAsync(..., preferCache: true)`. The server is the single source of truth for the alias/JOIN rules so an agent-facing tool can reuse them later; the browser keeps a local copy of the same rules only as an offline fallback when the endpoint fails or no connection is selected. A new request aborts the previous one, so a fast typist does not get stale suggestions. No debounce is needed because the schema is cached on the server and the in-flight request is cancelled.

- Suggestion sources: tables and columns of the active connection/database, a small static keyword list, foreign-key relationships, and columns from the last query result as a fallback when schema is unavailable.
- **JOIN recommendations.** `TableSchema.foreignKeys` (column, referencesTable, referencesColumn) gives both directions of a relationship: the referenced table from the current table's own FKs, and tables that reference the current table. After `JOIN`, suggest related tables first and offer a snippet insertion such as `JOIN orders ordr ON usr.id = ordr.user_id`, using the alias already assigned in the alias map (or generating one when needed). Tables already joined are suppressed. After `ON`, suggest the FK equality pair for the chosen table. Unrelated tables remain available below the related ones, so the provider never blocks a valid query. This is graph lookup over the server-side `DatabaseSchemaInfo`; it adds no dependency and no binary size.
- **Suggestion keyboard behavior.** Both keys are enabled through Monaco's suggestion options. `Tab` is the replace gesture: with the suggestion list open it accepts the highlighted item and replaces the partial word; with no list open it replaces the word with the best match when `tabCompletion` is enabled. `Enter` is the apply gesture: it commits the highlighted item from the open list, and for snippet items such as a JOIN clause it inserts the full text and places the cursor at the first tab stop. Enter inserts a newline only when no suggestion list is open, and Run stays on Ctrl/Cmd+Enter so it can never be triggered by accepting a suggestion.
- **Automatic alias generation.** Aliases are built from the underscore-separated segments of a table name. The leading segment contributes only its first character. For each later segment, a segment of three characters or fewer is kept whole, while a longer segment contributes only its first character. Concatenating those pieces in order gives the alias. For a single-segment name the alias is its first character followed by up to three of its following consonants. A one-character result from the segment rule is replaced by the first two plus the last two characters of the table name. A two-character result is kept as-is (`mst_route` -> `mr`, `mst_order` -> `mo`); it is never expanded. When the resulting alias collides with an alias already used in the query, the colliding table extends it with consonants taken from the table name one at a time, combining from the front and the back progressively until the alias is unique. No vowels or underscores are added. Section 9.5 shows the accepted fallback order. The rule is generic and domain-independent; no table-specific list is stored in this spec, and section 9.5 uses only throwaway dummy names for illustration.
- Context rules applied to the text before the cursor, after string literals and comments are stripped:
  - previous keyword `FROM`, `UPDATE`, `INTO` -> tables; after `JOIN` -> foreign-key-related tables first, then the remaining tables
  - previous keyword `SELECT`, `WHERE`, `SET`, `ON`, `GROUP BY`, `ORDER BY`, `HAVING` -> columns
  - `alias.` or `table.` -> columns of that table only, using a regex-built alias map from `FROM t a` / `JOIN t b`
  - otherwise -> keywords, tables and columns mixed
- Completion items carry `kind` (table vs column) and `detail` (data type, PK marker).
- No grammar validation, no error squiggles, no CTE or cross-statement alias resolution in v1.

### 6.3 Row limit

Reuse `BROWSE_LIMIT_OPTIONS`, `DEFAULT_BROWSE_LIMIT` and the shadcn `Select` from `DataGrid.tsx`.

- Classification of the statement uses the same string/comment stripping approach as `Eling.Core.SqlSafety` before looking for an existing bound. A bound written by the user always wins; `LIMIT` inside a literal or comment does not count.
- For a boundless read statement (SELECT or WITH ... SELECT), append ` LIMIT <n>` and send `maxRows: n` to `/api/databases/{id}/query`.
- Mutations go to `/mutate` untouched and never receive an injected limit.
- Decision (builder call, not a user decision): changing the dropdown does not trigger a re-run. The current run's result stays on screen and the new limit takes effect on the next Run, with an "auto-LIMIT n" hint near Run. Auto re-running arbitrary user SQL could re-execute a mutation, so the safety cost outweighs the convenience.

### 6.4 Server-side file store (core layer)

New `ISqlFileStore` / `SqlFileStore` in `Eling.Core.Sql...`, registered in `DashboardServices` and the MCP host alike.

- One file `sql-files.json` under `CentralAgentDirectory.Resolve()`, read and written atomically (temp + move) under a named `CacheFileLock`.
- A row: `{ id, name, sql, connectionId, database, version, updatedAt, updatedBy }`. `name` is unique and validated; file identity is the id, never a filesystem path derived from user input.
- `ListAsync`, `GetAsync(id)`, `CreateAsync(input)`, `UpdateAsync(id, expectedVersion, input)`, `DeleteAsync(id)`. `UpdateAsync` throws a version-conflict exception when `expectedVersion` is stale.
- A corrupt or missing file degrades to an empty store, like `JsonWorkspaceRegistry`.

### 6.5 REST and realtime (backend layer)

- `GET /api/db/sql-files` list, `GET /api/db/sql-files/{id}`, `POST /api/db/sql-files`, `PUT /api/db/sql-files/{id}` with `expectedVersion`, `DELETE /api/db/sql-files/{id}`. All use the standard envelope; a stale `expectedVersion` answers 409.
- A typed `SqlFileBroadcaster` carrying the changed file snapshot, mapped to `GET /api/events/sql-files` on the owner only. On connect each subscriber receives the current list as its first frame. Peers notify the owner through `/api/coordinator/notify-change` with reason `sql-files`, mirroring the commit-lease bridge.
- The frontend subscribes with the existing SSE hook pattern. On a frame:
  - if the open file has no unsaved local edits, replace the editor content and update `version` quietly;
  - if it is dirty, show the conflict banner with "Load remote" (discard local draft) and "Keep mine" (PUT with the frame's version as `expectedVersion`, overwriting).
- Auto-save is on by default for every query file; there is no manual save toggle. It uses an 800 ms debounce after the last keystroke, plus a save on tab close and on window blur. Save failures keep the draft dirty and show a status indicator; nothing is silently dropped.

### 6.6 Verification

- `pnpm --filter eling-dashboard exec tsc --noEmit` for frontend type checking. Do **not** run `pnpm build` while `next dev` serves 4427, because both use `.next/`.
- Backend/core tests via `scripts/test-backend.ps1`, with new unit tests for the store, the version conflict, the limit helper and the completion context rules.
- Live check with two browser tabs: edit in A, confirm B updates without refresh; edit both before a save, confirm the banner appears and both recovery actions behave.
- Measure the published single-file size after implementation and compare with the 59.4 MB baseline.

## 7. Left to the builder

Exact component filenames, the string/comment stripping helper's location (reuse versus extract from `SqlSafety`), and the specific debounce interval if 800 ms proves too aggressive in live use.

## 8. Builder-check resolutions

Settled by the author; these do not need user input:

- **Tab/file identity.** Every query tab is 1:1 with a server-side named file. Auto-save is the default, not an opt-in: a new query is persisted immediately and then on every debounced edit. A file created with the New SQL query button gets the generated name `New SQL N`, where N is the next free positive integer among existing files (gaps after deletion are reused). The name stays until the user renames it; an explicit rename replaces the generated name permanently. Opening from a table uses the table name instead. Tabs are renameable inline. There are no local-only scratch buffers.
- **Monaco dependency.** `monaco-editor` will be added to the dashboard manifest. Static-export asset and worker handling are builder details. Because the pre-commit hook runs all four test layers when package manifests change, the manifest change lands in its own commit rather than inside a frontend-only commit.
- **SSE frame shape.** The owner re-reads the store on change and broadcasts the full file list, matching the skills and commit-lease owner pattern. `/api/coordinator/notify-change` stays a reason-only string; no relay DTO is needed.
- **Stale open tabs.** A file removed elsewhere closes the corresponding tab with a notice; a rename elsewhere updates the tab label silently. `Save on tab close` means flushing a pending debounced save, never deleting the file.
- **Picker changes.** Changing connection or database marks the file dirty and participates in auto-save, but never re-runs a query. `limit` stays client-only view state.
- **File discovery surface.** Settled as tab-bar only, because the user's stated need is a **New SQL query** action that works outside any table. The workspace has a prominent "New SQL query" button; open tabs are the file list, rename is inline, and deletion is a tab context-menu action with confirmation. A separate saved-file list panel is not built in v1 and can be added later without changing the store contract.
- **Placement.** The user placed both the New SQL query button and SQL management on the Databases page itself. The editor occupies the existing `rightTab === "sql"` pane of `Databases.tsx`, beside the connection tree; no new route or standalone page is introduced.

## 9. Dummy samples

Illustrative only; none of these names or values are stored as domain rules.

### 9.1 Query and injected limit

Editor content:

```sql
SELECT usr.id, usr.email, ordr.total
FROM users usr
JOIN orders ordr ON usr.id = ordr.user_id
WHERE usr.email LIKE '%@gmail.com%'
```

With the Limit dropdown set to `100`, the statement has no explicit bound, so the request to `/api/databases/{id}/query` carries:

```json
{
  "sql": "SELECT usr.id, usr.email, ordr.total\nFROM users usr\nJOIN orders ordr ON usr.id = ordr.user_id\nWHERE usr.email LIKE '%@gmail.com%' LIMIT 100",
  "maxRows": 100,
  "database": null
}
```

If the user writes `LIMIT 25`, nothing is appended and `maxRows` becomes `25`.

### 9.2 Schema fragment driving autocomplete

```json
{
  "tables": [
    {
      "name": "users",
      "columns": [
        { "name": "id", "dataType": "int", "isPrimaryKey": true },
        { "name": "email", "dataType": "varchar(255)" }
      ]
    },
    {
      "name": "orders",
      "columns": [
        { "name": "id", "dataType": "int", "isPrimaryKey": true },
        { "name": "user_id", "dataType": "int" },
        { "name": "total", "dataType": "decimal(10,2)" }
      ],
      "foreignKeys": [
        { "column": "user_id", "referencesTable": "users", "referencesColumn": "id" }
      ]
    }
  ]
}
```

Typing `JOIN` after `FROM users usr` offers `orders ordr ON usr.id = ordr.user_id` first because of that foreign key; `users` is suppressed because it is already joined. Typing `usr.` after the alias offers `id` and `email`.

### 9.3 Saved file list

```json
[
  {
    "id": "01KQ8M2F7A",
    "name": "New SQL 1",
    "sql": "SELECT 1",
    "connectionId": "conn-mysql-local",
    "database": null,
    "version": 1,
    "updatedAt": "2026-11-27T04:10:00Z",
    "updatedBy": "dashboard"
  },
  {
    "id": "01KQ8M3B9C",
    "name": "Daily active users",
    "sql": "SELECT DATE(created_at) AS day, COUNT(*) AS n\nFROM users\nGROUP BY 1\nLIMIT 100",
    "connectionId": "conn-mysql-local",
    "database": "app",
    "version": 7,
    "updatedAt": "2026-11-27T06:42:00Z",
    "updatedBy": "dashboard"
  }
]
```

The second file shows a user-chosen name replacing a generated one; the first still carries its generated name.

### 9.4 SSE frame

```text
data: {"code":"ok","message":"success","data":{"files":[{"id":"01KQ8M2F7A","name":"New SQL 1","version":2,"sql":"SELECT 2"}]}}
```

The first frame on connect carries the whole list; later frames carry the whole list re-read from the store after a mutation.

## 10. Implementation notes and verification

Implemented in the working tree on 2026-11-27. No commit and no push were made.

- Core: `Eling.Core.Database.SqlFiles` (`SqlFile`, `ISqlFileStore`, `SqlFileStore`, version-conflict exception), stored in `sql-files.json` in the central agent directory under a named cross-process lock and atomic writes.
- Backend: `/api/db/sql-files` CRUD with 409 on a stale `expectedVersion`, `SqlFileBroadcaster`, and `/api/events/sql-files` mapped on the dashboard owner. All broadcaster handler parameters carry `[FromServices]` — without it minimal APIs infer a concrete class as a request body and break unrelated test hosts that map the SSE group.
- Frontend: `sql-workspace/` on the existing Databases `sql` pane. A tab opened from a table carries `source: "table"`, fixes its database and shows no database selector; a standalone tab carries `source: "new"` and shows the selector. The value is stored in the file row so it survives reload. Monaco is loaded through `import("monaco-editor")` in an effect (the ESM subpath has no type declarations here). The explorer's "Query table" action opens a prefilled file through a `tableRequest` prop. No save button; status indicator only. The alias rules in 6.2 and 9.5 are the final result of the user's refinements and supersede the earlier drafts in the chat.
- Completion: `Eling.Core.Database.SqlCompletion` (`SqlAlias`, `SqlCompletionItem`, `SqlCompletionService`) owns the alias/JOIN rules; `POST /api/databases/{id}/completions` exposes them using the cached schema. The Monaco provider only maps the response and aborts superseded requests; it keeps the local rules for offline fallback only.
- Known limitation: realtime propagation is in-process on the dashboard owner. Cross-process relay from a peer backend is not implemented in this pass; two browsers on the same backend stay live.

Verification: `pnpm --filter eling-dashboard exec tsc --noEmit` passed; frontend Vitest passed 32 files / 336 tests; backend tests passed 1367/1367; core tests passed 1099/1099 (one unrelated flaky audit-buffer file-lock test passed when rerun alone); live smoke against a temporary 4417 backend confirmed create `New SQL 1`, versioned update, and delete, after which that backend was stopped. The published single-file size was not re-measured because `pnpm build` would disturb the running 4427 dev server. After implementation the user changed the REST prefix from `/api/sql-files` to `/api/db/sql-files`; code, tests, this spec and the plan were updated, and the endpoint tests plus tsc were rerun green. The live 4417 backend in the logs still shows the old prefix because it had not been restarted after that change; no new SQL-file errors appeared in the backend log. The only error cluster in the log is the pre-existing port-4317 peer-promotion timeout from another process, unrelated to this feature. A later pass moved completion to the server: `SqlCompletionService` and `SqlAlias` were added with 15 focused core tests (alias samples, collision, dot/table/JOIN/keyword contexts), the `/api/databases/{id}/completions` route was added, the Monaco provider was reduced to a thin client with abort-on-supersede and an offline fallback, and Core + Backend builds, tsc and the frontend suite were rerun green. No agent-facing MCP tool was added in this pass — that is the next step for reuse.

### Live dashboard check (2026-11-27)

Opened the Databases page at 4427 in the in-app browser and exercised the standalone SQL flow. Findings and fixes:
- Monaco threw repeated `editorWorkerService` errors because Next rewrote its `import.meta.url` worker URL into a fragment a blob worker cannot resolve. Fixed by installing a quiet no-op `MonacoEnvironment.getWorker`; the app only uses main-thread features. A fresh tab then showed no console errors.
- The standalone SQL tab still rendered the Data/Schema/SQL/DDL switcher and the inner query tab strip. Fixed: both are hidden when the active top-level tab has `kind === "sql-query"`.
- Reload restored a stale plain tab beside the new SQL tab, producing two "SQL · New SQL 13" tabs and an empty "No SQL file open" pane. Fixed by migrating legacy `New SQL N` tabs to `sql-query` on load, deduplicating by name, restoring from the URL as an SQL tab, and resolving the file by name when `sqlFileId` is missing.
- The toolbar showed a connection id instead of its name. Fixed by giving each `SelectValue` explicit content.
- Limitation observed, not a code fault: Run against `prd-bbone-ibl-mysql-00` returned "database unavailable" because that production connection is not reachable from this machine and its boundary runs on the server. Repeated with `dev-ibl-postgres-billing` and `SELECT 1 AS n`: the result grid showed `n | 1`, confirming the editor -> `/query` -> grid path end to end with no console errors.
- A stale browser tab loaded before these fixes kept auto-saving its old connection choice and overwrote the test file; this is the intended last-write-wins behavior. Such tabs need a refresh to pick up new code.
- Delete confirmation uses the shadcn `AlertDialog`, never `window.confirm`. It carries a "Don't ask for 10 minutes" checkbox whose suppression lives in `sessionStorage` under `eling.sql.delete.skipUntil` for 10 minutes; within that window the next delete proceeds without a dialog. Verified in the browser: the dialog appeared with title, description, checkbox and Cancel/Delete actions, and after checking the box the following delete skipped the dialog entirely.
- A refresh restores the **set of sub-tabs that was open** for the active top-level tab, with the last active one selected — not just one tab and not the whole server-side history. The id set is stored per top-level tab in `sessionStorage` under `eling.sql.openTabs:<topKey>`; the selected id remains in `eling.sql.lastActiveTab`. When no saved set applies, the newest matching file is used as a single tab.
- The dropdown limit is never persisted into the file: a table-prefilled query is saved as `SELECT * FROM <table>` and becomes `SELECT * FROM <table> LIMIT <n>` only in the `/query` request body. An explicit `LIMIT` written by the user in the file still wins.
- Wheel semantics on tab strips: vertical wheel (`deltaY`) switches to the next/previous tab; horizontal wheel (`deltaX`) scrolls the strip itself. A 150 ms cooldown keeps one wheel gesture from jumping several tabs. Applied to both the top-level explorer tab strip and the SQL sub-tab strip. Not live-verified because Playwright was removed after this change; tsc and 336 frontend tests passed.
- Sub-tabs are easier to hit: chips have larger click area (`px-2.5 py-1.5`, gap-2), the active chip is highlighted, the whole label is a button with the full name as its title, the delete target is a padded button with hover feedback, and the strip scrolls horizontally with the mouse wheel. No live browser re-check was possible because the Playwright tool was removed after this change; tsc and the frontend suite passed.
- The sub-tab row never wraps: its parent uses `flex` without `flex-wrap`, each tab is `shrink-0 whitespace-nowrap`, and the strip keeps `min-w-0 flex-1 overflow-x-auto`, so the "New SQL query" button stays on the same line no matter how many tabs exist. Verified with 20 sub-tabs: `flexWrap=nowrap`, button top aligned with the row, 0 console errors.
- Stress check: on one `trx_accident` table tab, 20 sub-tabs were created by repeated clicks; the strip showed `trx_accident`, `trx_accident 2` ... `trx_accident 20`, horizontal scrolling handled the width, and the console stayed at 0 errors. Screenshot saved as `sql-20-subtabs.png` at the workspace root.
- Verified on a table tab: clicking "New SQL query" added a second sub-tab beside the restored one, with SQL `SELECT * FROM \`trx_accident\`` and no stored `LIMIT`; console stayed clean.
- Each click on the pane's "New SQL query" adds another tab to the sub-tab strip; it no longer reuses and replaces an existing tab with the same name. Names get a numeric suffix (`trx_accident`, `trx_accident 2`, ...) so repeated queries stay distinct. Verified in the browser: several suffixed sub-tabs appeared in the strip while the top-level tab stayed on `trx_accident`.
- The two "new" buttons are deliberately different: the header "New SQL" calls `createStandaloneSql` and adds a top-level tab; the pane's "New SQL query" adds a tab to the sub-tab strip of the current top-level tab. On a table tab it creates a query prefilled from that table; on a standalone SQL tab it creates a grouped sub-query. Verified in the browser: clicking the pane button on the `trx_accident` SQL tab added a `` `trx_accident` `` sub-tab below the pane switcher while the top-level tab and URL stayed on `trx_accident`; console stayed clean.
- "New SQL query" inside a table's SQL pane appeared to do nothing: the POST succeeded but the created file came back with `source: "new"` from a backend that predates the source field, so the table-scoped filter hid it. Fixed by also matching a file whose name equals the table name (quoted or plain), reusing an existing query for that table instead of creating duplicates, and surfacing POST failures in the pane. Verified in the browser: clicking the button on the `trx_accident` SQL tab now opens the editor and toolbar.
- With Playwright driving the visible Monaco line, typing `SEL` showed only the `SELECT` suggestion; Tab replaced the token with `SELECT`. Before the fix the list showed every keyword/column in alphabetical order because Monaco does not filter custom items and the trailing token was not extracted when no context keyword preceded it. The provider now filters labels by the trailing token and loads the active connection's schema on mount.
- The editor/result separator was verified in the DOM: `role=separator`, `cursor: row-resize`, and dragging it changed the editor pane from 220 px to 253 px with the result pane taking the remainder. Console stayed at 0 errors, 0 warnings.

### 9.5 Alias generation samples

Throwaway names only, one use per rule case:

```text
mst_order        -> mo        same pattern as mst_route; two-character initials are not expanded
mst_inv          -> minv      later segment inv has three characters, kept whole
mst_price_code   -> mpc       later segments price -> p and code -> c
mst_product_code -> mpcd      mpc is taken; the last consonant d of the table name is appended
                 -> mprcd     if mpcd is also taken, the next consonant r from the front of the name is added (mprc is accepted as the shorter variant)
driver           -> drvr      the generated d is one character, so the first letter is followed by the first three consonants
orders           -> ordr      same rule: o followed by r, d, r
```

The generated alias is what appears in JOIN snippets and after `alias.`. A user-assigned alias always wins over a generated one.
