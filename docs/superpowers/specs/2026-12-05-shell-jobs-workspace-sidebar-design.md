# Shell Jobs Workspace Sidebar Design

**Date:** 2026-12-05
**Status:** Approved short design: add workspace sidebar only; do not change sandbox policy.

## Intent

`Shell Jobs` is standard-looking, but its registry is global. Add a workspace scope panel so users can filter `Shell Jobs` by workspace without adding a separate backend create route. This is a view/scope change, not a `ShellGuard` change.

## Goals

- Use repo standard `WorkspaceScopePanel` + `WorkspaceSelect`, `All workspaces`, shared `WorkspaceSelection`, `selectAll`, `selectOnly`, `toggleRoots`.
- Use `useWorkspaceRows`, `GET /api/coordinator/workspaces`, server-computed workspace grouping, no new workspace list.
- `Shell Jobs` title remains exactly `Shell Jobs`, no `Background`, no `Eling Dev -`.
- `Shell Jobs` list remains server-sorted `GET /api/shell/jobs?sort=&order=`, `ShellJobSort`, unknown sort falls back, no client re-sort. `workspace` scope does not change sorting keys.
- `All workspaces` shows global `ShellJobStore` list. A specific workspace shows only `ShellJobRecord`s whose `workingDirectory` is at or under that workspace root, path-bounded case-insensitive on Windows, exact root match allowed, no `workspaceId` persistence migration.
- `workingDirectory` `.` / `..` real jobs are stored resolved full path by `ShellJobLauncher`; test seeds with `.` count as current root only if under selected root.
- `Start` / `Restart` / `Stop` controls stay `POST /api/shell/jobs/{id}/restart` and `POST /api/shell/jobs/{id}/stop`, shadcn `AlertDialog`, no `window.confirm`, disabled while mutation in flight, inline error. `Start` / `Restart` still only for not `Running`; `Stop` only `Running`.
- no arbitrary dashboard create route, no command editing, no auto-restart, no persistence schema change.

## Non-goals

- No `ShellGuard` relaxation. `RestrictToAllowedDirectories`, `ShellSessionRoot.Root`, `allowedDirectories`, `shell_disabled`, `guardrail_violation`, `command_blocked`, `not_found`, `sandbox_violation`, `invalid_argument` remain. `workspace sidebar` does not add `allowedDirectories`.
- No `ShellJobStore` `workspaceId` addition, no `ShellJobRecord` schema change.
- No new `GET /api/shell/jobs?workspace=` backend filter in this phase. No shell-config change. No auto-commit.
- `wails dev` `C:\work\bbone\bbone-rbac-mgmt-go` still `sandbox_violation` from `C:\work\eling-agent` `Start` unless allowed separately. Filtering it under `bbone-rbac-mgmt-go` does not bypass `ShellGuard`.

## Approaches considered

1. **Shared workspace sidebar + client workspace filter, no backend change.** Chosen. `ShellJobStore` global, `GET /api/shell/jobs` unchanged, `workingDirectory` under `workspaceRoot`. Minimal, standard UI, no sandbox change.
2. **Shared workspace sidebar + backend `GET /api/shell/jobs?workspace=`.** Deferred. `ShellJobSort` and `sorting-standard` can be preserved, but `ShellJobStore` has no `workspaceId`; `workingDirectory` matching would move server-side; unnecessary for this phase.
3. **Only fix `Start` `sandbox_violation`.** Rejected as scope. That requires `allowedDirectories` / `ShellSessionRoot` / `ShellGuard` policy, not a sidebar, and `ShellJobEndpointTests.Restart_OutsideAllowedDirectory_IsSandboxViolation_NoNewRecord` pins rejection.
4. **Custom `Shell Jobs`-only sidebar.** Rejected. Repo already has shared `WorkspaceScopePanel` / `WorkspaceSelect` / `WorkspaceSelection`.

## Design

### `ShellJobs.tsx`

- `ShellJobs` renders `WorkspaceScopePanel` and `WorkspaceSelect`, `ShellJobsCard` inside full-height `flex min-h-0` + `overflow-hidden`.
- `useWorkspaceRows`, `allRoots`, `workspaceSelection`, `applySelection`.
- `workspaceSelection` persisted like other lists: `workspace` URL + `localStorage` + default `selectAll()`. A pure helper `shell-jobs-scope.ts` `workspaceSelectionFromParams`, `writeWorkspaceSelection`, `jobInWorkspace`, `jobWorkspaceRoot`.
- `WorkspaceScopePanel` `onSelectAll`, `onSelectOnly`, `onToggleRoots`; `WorkspaceSelect` same handlers.
- `ShellJobsCard` receives `workspaceSelection`; `visibleJobs` = existing `jobQuery` filter AND `jobInWorkspace(job, selection, allRoots)`. Existing `jobSort` / `jobOrder` query `sortQuery` passed to `listJobs` unchanged.
- `Shell Jobs` no `workspaceName` re-sort; `ShellJobSort` server order preserved.

### `jobInWorkspace`

- `kind === all` returns true.
- `kind === workspaces` requires `job.workingDirectory` at or under any selected root; `root` match itself true; separator path-bounded `C:\A` not match `C:\AB`; case-insensitive on Windows. If `workingDirectory` `.`, `..`, blank: no false positive unless `workspaceRoot` matches `ShellSessionRoot` only when stored real `.`. `workspaceName` unchanged.
- `allRoots` used for `toggleRoots`. Unknown workspace roots in selection keep working like shared `WorkspaceSelection`.

### No backend shell changes

`ShellEndpoints`, `ShellGuard`, `ShellJobStore`, `ShellJobSort`, `ShellJobRecord`, `ShellJobLauncher`, `ShellJobStatus`, `POST /api/shell/jobs/{id}/restart`, `POST /api/shell/jobs/{id}/stop`, `GET /api/shell/jobs` `sort=&order=`, `GET /api/coordinator/workspaces` `ShellGuard.Validate(current.Command, current.WorkingDirectory)`, `ShellSessionRoot.Root`, `restrictToAllowedDirectories`, `allowedDirectories`, `POST /api/shell/jobs` no create. `ApiEnvelopeMiddleware` `{code,message,data}`.

## Amendment: log viewer uses Monaco with ANSI decorations

The Shell Jobs log is now a read-only Monaco editor, matching the editor already used by Apiker. Monaco was chosen over a styled `<pre>` for its built-in find and its handling of long logs. The model holds ANSI-free text; `parseAnsiLine` in `ansi.ts` returns clean text plus ranges, and `LogEditor.tsx` paints those ranges with `editor.createDecorationsCollection`. Log search filters on the clean lines and passes the raw lines to the editor, so the search matches the words on screen and the colours survive. A `Wrap` switch toggles Monaco `wordWrap` (`on`, the default, versus `off`); it uses `usePersistedState` on `wrap`, so `?wrap=off` and `localStorage` remember it. New tails replace the model value and restore the editor's previous scroll position; when auto scroll is on, the editor then reveals the newest line. The existing card's onScroll signal still disables auto scroll while reading earlier lines. ANSI file bytes and `shell_job_log` output are unchanged. The editor uses a fixed dark terminal theme so the ANSI palette has a stable background. The 16 standard and bright foreground colours plus bold are supported; 256-colour and RGB SGR operands are skipped and their text stays plain.

## Verification

- `pnpm --filter eling-dashboard exec tsc --noEmit`
- `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`
- `pnpm --filter eling-dashboard exec eslint src/app/dashboard/shell-jobs`
- `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJob --artifacts-path .bin-test`
- `ShellJobsCard.test.tsx`, `job-sorting` existing, `ShellJobEndpointTests`, `ShellJobSortTests` existing.
- no `pnpm build`, no `next build` while 4427.
- no kill, no auto-commit.
