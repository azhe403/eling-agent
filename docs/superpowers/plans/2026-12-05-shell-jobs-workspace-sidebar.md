# Shell Jobs Workspace Sidebar Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a standard workspace scope sidebar to `Shell Jobs`, filtering the global shell-job list by `workingDirectory`, without changing `ShellGuard` or `ShellJobStore` schema.

**Architecture:** `ShellJobs.tsx` mounts shared `WorkspaceScopePanel` + `WorkspaceSelect`, loads `useWorkspaceRows`, keeps `WorkspaceSelection` persisted `workspace` URL + localStorage + `All workspaces`. `ShellJobsCard` receives `workspaceSelection` and `allRoots`, applies `jobInWorkspace` after existing `jobQuery`, leaves `sortQuery` `GET /api/shell/jobs?sort=&order=` unchanged. No backend `ShellGuard` / `ShellJobStore` changes.

**Tech Stack:** Next.js React TypeScript dashboard, shadcn `AlertDialog`, shared `WorkspaceScopePanel` / `WorkspaceSelect` / `WorkspaceSelection`, .NET `ShellJobStore` / `ShellJobSort` / `ShellGuard`, xUnit, Vitest, `usePersistedState`.

**Spec:** `docs/superpowers/specs/2026-12-05-shell-jobs-workspace-sidebar-design.md`

## Global Constraints

- Full English artifacts; user chat may be Indonesian; no proprietary product naming in docs.
- no em dash in added user-facing copy; no `window.confirm`; confirmations shadcn `AlertDialog`; no dead controls.
- no auto-commit; no worktree; no kill; no `pnpm build` / `next build` while dashboard 4427. Use `pnpm --filter eling-dashboard exec tsc --noEmit`. Backend verify `dotnet test`, separate output `.bin-test`, no `SKIP_HOOK`, no `--no-verify`.
- LITE/changed tests only. `Shell Jobs` page title exactly `Shell Jobs`, no `Background`, no `Eling Dev -`.
- `Shell Jobs` `ShellJobStore` global `GET /api/shell/jobs`; `ShellJobRecord` no `workspaceId`; no persistence schema change; no arbitrary dashboard create route; no command editing; no auto-restart.
- server sorts `GET /api/shell/jobs?sort=&order=`, `ShellJobSort`, `sort=name&order=asc` default, unknown falls back, `workspace` sort key unchanged `workspaceName(workingDirectory)`, `ShellJobSort.WorkspaceName`; client never re-sorts. `workspace` scope separate from `sort=workspace`.
- `workspace` scope `All workspaces` + `WorkspaceSelection` `kind=all|workspaces`; URL `workspace`, localStorage, default `selectAll()`. `WorkspaceScopePanel`, `WorkspaceSelect`, `GET /api/coordinator/workspaces`, `useWorkspaceRows`, `allRoots`, `toggleRoots`. `workspace` scope does not group jobs client-side.
- `ShellGuard.Validate`, `ShellSessionRoot.Root`, `RestrictToAllowedDirectories`, `allowedDirectories`, `shell_disabled`, `invalid_argument`, `not_found`, `sandbox_violation`, `guardrail_violation`, `command_blocked`, `ShellJobStatus.Lost` `internal_error`; `POST /api/shell/jobs/{id}/restart` `ShellJobLauncher.Start`, no `ShellGuard` bypass. `sandbox_violation` `wails dev` `C:\work\bbone\bbone-rbac-mgmt-go` from `C:\work\eling-agent` not fixed by sidebar. `ApiEnvelopeMiddleware` `{code,message,data}`.
- `Start` / `Restart` `POST /api/shell/jobs/{id}/restart`, `startJob = restartJob`, `Stop` `POST /api/shell/jobs/{id}/stop`. `Start` / `Restart` not `Running`, `Stop` `Running`, `busy`, inline error. `ShellJobStore` `ShellJobSort` no changes.
- `docs/sorting-standard.md`, `docs/watcher-standard.md`, `docs/persisted-state.md`, `docs/persisted-state` persisted URL > storage > default. `src/frontend/Eling.Dashboard/AGENTS.md` read Next docs.

## Review Focus

1. `All workspaces` `ShellJobStore` global jobs shown. Filtering a workspace hides jobs but does not change `sortQuery`, selection controls, `Start` `Restart` `Stop`.
2. `workingDirectory` under root matching is path-bounded `C:\A` vs `C:\AB`, `C:\A` vs `C:\A\b`, `C:\A` itself, case-insensitive Windows, `\` vs `/`, no `C:\work\bbone` matching `C:\work`, `workspaceName` no re-sort.
3. `wails dev` `C:\work\bbone\bbone-rbac-mgmt-go`. Filtering `bbone-rbac-mgmt-go` displays it but `Start` `ShellGuard.Validate` `ShellSessionRoot.Root` `C:\work\eling-agent` `allowedDirectories` `C:\work` `restrictToAllowedDirectories=true` `sandbox_violation`. `no workspace bypass`.
4. `workspace` URL + localStorage `workspace` persisted; `sort=&order=` preserved; `jobQuery` + `logQuery` preserved; `All workspaces` restores. `jobQuery` no re-sort.
5. `ShellGuard` no change; `POST /api/shell/jobs` no create; `ShellJobEndpointTests.Restart_OutsideAllowedDirectory_IsSandboxViolation_NoNewRecord`, `Restart_BlockedCommandPolicy`, `Restart_ShellDisabled`, `Restart_UnknownId`, `Restart_RunningJob` `ShellJobEndpointTests`, `ShellJobSortTests`, `ShellJobToolTests` `Start_RefusedByGuardrail`.
6. `Shell Jobs` `ShellJobSort`, `ShellJobStore`, `ShellGuard`, `ShellJobLauncher`, `ShellJobEndpointTests`, `ShellJobSortTests` backend output unaffected.

---

### Task 1: Pure workspace scope model for Shell Jobs

**Files:**
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/shell-jobs-scope.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/shell-jobs-scope.test.ts`

**Interfaces:**
- Consumes: `WorkspaceSelection`, `selectAll`, `selectOnly`, `toggleRoots` from `@/components/workspaces/selection`; `ShellJobRecord` `workingDirectory`.
- Produces: `jobInWorkspace(job: Pick<ShellJobRecord, "workingDirectory">, selection: WorkspaceSelection, allRoots: readonly string[]): boolean`; `jobWorkspaceRoot(workingDirectory: string): string`; `applyShellJobWorkspaceSelection(selection: WorkspaceSelection, ...): WorkspaceSelection` not needed; `WORKSPACE_PARAM = "workspace"`. `pathInside(root, directory)`. `ShellJobs` owns `applySelection`.
- `workspaceSelectionFromParams(searchParams: URLSearchParams): WorkspaceSelection`; `workspaceSelectionParam(selection): string`. Backed by `usePersistedState`. `jobSortQuery` `sort=&order=` not touched.

- [ ] **Step 1: Write failing pure tests**

Add `shell-jobs-scope.test.ts`. `jobInWorkspace` `All workspaces`, single `C:\A`, `C:\A\b`, `C:\A` exact, `C:\AB` not, `/a/b` under `/a`, `/a/b` not `/ab`, case-insensitive, `.`, `..`, `""` no false match, `C:\work\bbone` not `C:\work`. `workspace` scope `kind=workspaces`, multiple roots. `ShellJobRecord` unaffected. `GET /api/shell/jobs` sortQuery separate.

- [ ] **Step 2: Run test to verify it fails**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs/shell-jobs-scope.test.ts`
Expected: FAIL module `shell-jobs-scope` missing.

- [ ] **Step 3: Implement `shell-jobs-scope.ts`**

`jobInWorkspace`: `kind=all` true. `workingDirectory` trim; normalize `\` `/`; root normalize; `pathBoundedInside`. `workingDirectory === root` true; `workingDirectory` starts `root + /`; root `/` careful; `.` `..` no match. No `workspaceName`. No `ShellJobSort`. No `ShellGuard`. `workspaceSelectionParam` / `workspaceSelectionFromParams` `workspace` values roots. `All workspaces` no `workspace`.

- [ ] **Step 4: Run test to verify it passes**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs/shell-jobs-scope.test.ts`
Expected: PASS.

- [ ] **Step 5: No commit** (no auto-commit).

### Task 2: `ShellJobs.tsx` workspace sidebar + `ShellJobsCard` filtering

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobs.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.tsx`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobs.test.tsx`

**Interfaces:**
- Consumes `WorkspaceScopePanel`, `WorkspaceSelect`, `WorkspaceSelection`, `selectAll`, `selectOnly`, `toggleRoots`, `useWorkspaceRows`, `usePersistedState`, `jobInWorkspace`. `ShellJobSort` unaffected. `ShellJobsCard` existing `jobSort`, `jobOrder`, `jobQuery`, `listJobs(sortQuery)`.
- `ShellJobsCard` props `workspaceSelection`, `allRoots`. `visibleJobs = jobs.filter(jobQuery...).filter(job => jobInWorkspace(job, workspaceSelection, allRoots))`. `jobs` order unchanged. `workspaceName` unchanged. `Start` `Restart` `Stop` unchanged.

- [ ] **Step 1: Write failing frontend tests**

`ShellJobsCard.test.tsx`: default `workspaceSelection=selectAll`, `allRoots=[]`, existing tests. Add `workspace` `workingDirectory` `C:\A\b`, `C:\A`, `C:\AB`, `C:\work\bbone\bbone-rbac-mgmt-go`. `bbone-rbac-mgmt-go` selected `workspace` hides `eling-agent`; `All workspaces` shows; `jobQuery` combined; `sortQuery` still `?sort=&order=` no `workspace=` passed to `/api/shell/jobs`; `Shell Jobs`; `Start` `Restart` `Stop` disabled logic unaffected; no restart called on filter.
`ShellJobs.test.tsx`: `WorkspaceScopePanel`, `WorkspaceSelect`, `All workspaces`, `useWorkspaceRows` `GET /api/coordinator/workspaces`, `useWorkspaceGroupMode`, `workspace` persisted, `selectOnly`, `toggleRoots`, `selectAll`, full-height `overflow-hidden`, no `ShellGuard` call, no `/api/shell/config` change.

- [ ] **Step 2: Run tests to verify fail**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx src/app/dashboard/shell-jobs/ShellJobs.test.tsx`
Expected: FAIL `WorkspaceScopePanel` / `workspaceSelection` missing.

- [ ] **Step 3: Implement `ShellJobs.tsx` + `ShellJobsCard.tsx`**

`ShellJobs.tsx`: `WorkspaceScopePanel` + `WorkspaceSelect`, `Shell Jobs`, `DashboardHeader`, `ShellJobsCard`. `useWorkspaceRows`. `allRoots`. `applySelection`. `workspaceSelection`. `ShellJobsCard workspaceSelection allRoots`. `ShellJobs` `workspace` scope. `ShellJobsCard` `workspaceName`. no `ShellGuard`. no `/api/shell/config`. no new `shell-job` `GET`. `sort` `order` existing.

- [ ] **Step 4: Run tests + typecheck + lint**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`
Expected PASS.
Run `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected no errors.
Run `pnpm --filter eling-dashboard exec eslint src/app/dashboard/shell-jobs`
Expected clean. no `pnpm build`.

- [ ] **Step 5: No commit** (no auto-commit).

### Task 3: Verify backend sandbox unchanged + whole feature

**Files:**
- No modify `ShellEndpoints.cs`, `ShellGuard.cs`, `ShellJobStore.cs`, `ShellJobSort.cs`, `ShellJobLauncher.cs`, `ShellJobRecord`. `ShellJobSortTests`. `ShellJobEndpointTests`. no new `ShellJobEndpointTests` create.
- Update `CHANGELOG.md` `[Unreleased]` `Shell Jobs workspace sidebar`. `docs/superpowers/specs/2026-12-05-shell-jobs-workspace-sidebar-design.md` `## Shipped` optional. no auto-commit.

**Interfaces:** No new backend interface.

- [ ] **Step 1: Run frontend checks**

`pnpm --filter eling-dashboard exec tsc --noEmit`; `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`; `pnpm --filter eling-dashboard exec eslint src/app/dashboard/shell-jobs`. Expected PASS/clean.

- [ ] **Step 2: Run backend `ShellJob` + `ShellGuard`**

`dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJob --artifacts-path .bin-test`; `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellGuard --artifacts-path .bin-test`. Expected PASS. `ShellGuard`, `ShellJobStore`, `ShellJobSort`, `POST /api/shell/jobs/{id}/restart`, `POST /api/shell/jobs` `POST` no create `ShellJobEndpointTests.Restart_OutsideAllowedDirectory_IsSandboxViolation_NoNewRecord`, `sandbox_violation` unchanged. no kill. no auto-commit.

- [ ] **Step 3: `ShellJobSort` no `workspace` conflict** `sort=workspace` `ShellJobSort.WorkspaceKey` + `workspace` `WorkspaceSelection` `workspace` `workspace=` only `GET /api/coordinator/workspaces`, not `/api/shell/jobs`. `GET /api/shell/jobs` `sort=&order=` no `workspace` `ShellJobSort`. `workspaceName`. no backend `GET /api/shell/jobs?workspace=`.

- [ ] **Step 4: no `ShellGuard` error regression** `Start` `wails dev` `C:\work\bbone\bbone-rbac-mgmt-go`. `ShellSessionRoot.Root`. `allowedDirectories`. `RestrictToAllowedDirectories`. `sandbox_violation`. `workspace sidebar` not sandbox. no `ShellJobStore`.

- [ ] **Step 5: No commit** no auto-commit. no `git add`. no `git commit`. no `SKIP_HOOK`. no `--no-verify`.
