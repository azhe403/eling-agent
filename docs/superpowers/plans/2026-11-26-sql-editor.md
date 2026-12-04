# SQL Editor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (native execution chosen by the user; no questions, no push).

**Goal:** Replace the Databases page textarea with a Monaco SQL workspace backed by auto-saved server-side files, autocomplete, a dynamic row limit and realtime SSE sync.

**Architecture:** Core owns a JSON file store with versioned rows; backend exposes REST + a typed SSE broadcaster on the dashboard owner; frontend owns a tabbed Monaco workspace on the existing Databases page `sql` pane.

**Tech Stack:** .NET 10 / ASP.NET Core minimal APIs / System.Text.Json; Next.js 16 static export / React 19 / shadcn; monaco-editor (self-hosted).

**Spec:** `docs/superpowers/specs/2026-11-26-sql-editor-design.md`

## Global Constraints

- English artifacts: docs, code comments, UI copy, test names.
- HTTP envelope `{ code, message, data }` applied by `ApiEnvelopeMiddleware`.
- One pre-commit layer per commit; do not push.
- No `pnpm build` while `next dev` serves 4427; verify with `pnpm --filter eling-dashboard exec tsc --noEmit`.
- Published binary baseline 59.4 MB; avoid `dt-sql-parser` / `monaco-sql-languages`.

## Review Focus

- Two browsers editing one file concurrently: LWW + conflict banner, no silent loss.
- `LIMIT` inside a string literal or comment must not suppress auto-limit.
- Alias rules: one-char -> first2+last2 (`driver` -> `drvr`); two-char kept as-is (`mst_route` -> `mr`, `mst_order` -> `mo`); collision -> append consonants progressively.
- Limit dropdown change must never re-run a mutation.
- File with no schema (Redis/ES/offline) must still offer keywords and last-result columns.

---

### Task 1: Core SQL file store

**Files:**
- Create `src/backend/Eling.Core/Database/SqlFiles/SqlFile.cs`
- Create `src/backend/Eling.Core/Database/SqlFiles/ISqlFileStore.cs`
- Create `src/backend/Eling.Core/Database/SqlFiles/SqlFileStore.cs`
- Create `src/backend/Eling.Core/Database/SqlFiles/SqlFileVersionConflictException.cs`
- Test `src/backend/Eling.Core.Tests/Database/SqlFileStoreTests.cs`

**Interfaces:**
- Produces: `ISqlFileStore` with `Task<IReadOnlyList<SqlFile>> ListAsync(CancellationToken)`, `Task<SqlFile?> GetAsync(string id, CancellationToken)`, `Task<SqlFile> CreateAsync(string name, string sql, string? connectionId, string? database, CancellationToken)`, `Task<SqlFile> UpdateAsync(string id, int expectedVersion, string name, string sql, string? connectionId, string? database, CancellationToken)`, `Task<bool> DeleteAsync(string id, CancellationToken)`.
- `SqlFile` record: `Id`, `Name`, `Sql`, `ConnectionId`, `Database`, `Version`, `UpdatedAt`, `UpdatedBy`, `Source` (`"table"` fixes the database and hides its selector; `"new"` shows it).

Steps: write failing tests (create/list/get/update/delete, stale version throws, next-free-name helper `NextName`); run core tests; implement store over `sql-files.json` in the central agent directory using atomic temp+move and `CacheFileLock`; run tests; leave uncommitted.

### Task 2: Backend REST + SSE

**Files:**
- Create `src/backend/Eling.Backend/Endpoints/SqlFileEndpoints.cs`
- Create `src/backend/Eling.Backend/Services/SqlFileBroadcaster.cs`
- Modify `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs` (map `/api/events/sql-files`)
- Modify `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs` (register store + broadcaster, owner watcher)
- Test `src/backend/Eling.Backend.Tests/Endpoints/SqlFileEndpointsTests.cs`

**Interfaces:**
- Consumes: Task 1 `ISqlFileStore`.
- Produces: `GET/POST/PUT/DELETE /api/db/sql-files`, `GET /api/events/sql-files` carrying full list snapshot.

Steps: write failing endpoint tests (list, create with `New SQL N`, stale version 409, delete); run; implement endpoints + broadcaster + DI + SSE route; run; leave uncommitted.

### Task 3: Frontend pure helpers

**Files:**
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/databases/sql-workspace/alias.ts`
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/databases/sql-workspace/sql-limit.ts`
- Test `.../alias.test.ts`, `.../sql-limit.test.ts`

**Interfaces:**
- Produces: `aliasForTable(name: string, used: readonly string[]): string`, `withAutoLimit(sql: string, limit: number): string`.

Steps: write failing tests for the exact dummy samples and for LIMIT-in-literal; run (use the `.mts` vitest config workaround if needed); implement; run.

### Task 4: Frontend workspace + Monaco + autosave + SSE

**Files:**
- Modify `package.json` (add `monaco-editor`)
- Create `sql-workspace/useSqlFiles.ts`, `sql-workspace/completion.ts`, `sql-workspace/SqlWorkspace.tsx`, `sql-workspace/MonacoSqlEditor.tsx`
- Modify `Databases.tsx`: render `SqlWorkspace` in `rightTab === "sql"`.

Steps: implement hook (fetch, create, debounced PUT, SSE subscribe, conflict banner state); implement the thin completion provider that POSTs to `/api/databases/{id}/completions` (server owns alias/JOIN rules, local rules only as offline fallback); implement Monaco client-only wrapper with local loader; implement workspace UI (New SQL query button, inline rename, tab context delete, connection/db pickers, limit dropdown, Run, result grid, status indicator); type-check with tsc --noEmit.

### Task 4b: Server-side completion

**Files:**
- Create `Eling.Core/Database/SqlCompletion/SqlAlias.cs`, `SqlCompletionItem.cs`, `SqlCompletionService.cs`
- Create `Eling.Backend/Dtos/SqlCompletionRequest.cs`
- Modify `Eling.Backend/Endpoints/DatabaseEndpoints.cs`: `POST /api/databases/{id}/completions`
- Create `tests/Eling.Core.Tests/SqlCompletionTests.cs`

Steps: port the alias/suggestion rules to C#; add the endpoint using `IDatabaseReadService.GetSchemaAsync(..., preferCache: true)` (reject Redis/Elasticsearch); test alias samples and suggestion contexts; build Core + Backend. An agent-facing MCP tool can wrap `SqlCompletionService` later without duplicating the rules.

### Task 5: Verification

Run backend/core targeted tests, tsc --noEmit, and a two-browser live check if servers are available; measure binary size after publish without pushing.
