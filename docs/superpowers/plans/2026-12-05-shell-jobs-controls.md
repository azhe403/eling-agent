# Shell Jobs Controls Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Shell Jobs page uses `Shell Jobs` title everywhere and has safe Start, Stop, Restart controls for existing jobs.

**Architecture:** Frontend adds three buttons and shadcn `AlertDialog` confirmation. Backend adds `POST /api/shell/jobs/{id}/restart`, which revalidates the stored command and working directory with `ShellGuard`, starts a new `ShellJobRecord` through `ShellJobLauncher`, and leaves the old record untouched.

**Tech Stack:** Next.js React dashboard, shadcn UI, .NET Minimal APIs, xUnit, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-05-shell-jobs-controls-design.md`

## Global Constraints

- No auto-commit. Commit only if user explicitly asks and repo hygiene gate passes.
- No dashboard arbitrary create route, no command editing, no auto-restart, no no-create-route reversal.
- Start is only for non-running jobs; Restart works on any job and stops a running one first (2026-12-15 amendment). Stop is only for running jobs.
- Start and Restart rerun stored `command` + `workingDirectory`.
- Re-run `ShellGuard.Validate`; reject `shell_disabled`, `invalid_argument`, `not_found`, `sandbox_violation`, `guardrail_violation`, `command_blocked`.
- Unknown job = 404. A running job is stopped first, not answered with 409 (2026-12-15 amendment). Launcher returns `ShellJobStatus.Lost` = 409 or 500 consistently with existing launcher handling; shell_job_start returns `internal_error` for Lost, so REST should return 409 for user action failure or 500 for server launch failure. Choose one and test it.
- Confirmations use shadcn `AlertDialog`, never `window.confirm`.
- Existing empty/loading/error states stay. Controls disabled while mutation in flight.
- Titles: `Shell Jobs`, no `Background`, no `Eling Dev -`.
- Standards checked: `docs/sorting-standard.md`, `docs/watcher-standard.md`, repo UI conventions, antislop DURING.
- Verify with `pnpm --filter eling-dashboard exec tsc --noEmit`, not `pnpm build` / `next build` while dev server on 4427.
- Backend test with `dotnet test`, no test cancellation.

## Review Focus

1. Clicking Start on a stopped job must not run anything until confirmation; test cancel vs confirm.
2. Clicking Stop on non-running job must not call stop; test disabled and endpoint 409.
3. Restart on a running job stops it first (identity check, whole tree) and then starts a new one; test the UI confirmation and the endpoint (old record `Stopped`/`restarted`, new record exists). Amended 2026-12-15, superseding "must not run again / 409".
4. Restart after user policy changes must re-run ShellGuard and reject blocked command; test.
5. Unknown job restart returns 404; test.
6. Old record remains unchanged and new record has new id; test.

---

### Task 1: Titles + frontend controls

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/page.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobs.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/shell-jobs-client.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`

**Interfaces:**
- Consumes: existing `stopJob(id)`, `refresh()`, `selected`, `busy`.
- Produces: `restartJob(id: string): Promise<ShellJobRecord>`; `startJob = restartJob`; `restart` and `start` handlers.
- Produces UI labels `Start`, `Stop`, `Restart`.
- Page title/header/card title exactly `Shell Jobs`.

- [ ] **Step 1: Write failing frontend tests**

Add tests:
- all titles show `Shell Jobs`, none show `Background shell jobs`.
- selected non-running job enables Start + Restart, disables Stop.
- selected running job enables Stop and Restart, disables Start (amended 2026-12-15).
- Start opens confirmation; Cancel does not call `restartJob`; Confirm calls `/api/shell/jobs/a/restart`.
- Restart opens confirmation; Cancel does not call `restartJob`; Confirm calls `/api/shell/jobs/a/restart`.
- Stop calls existing `/api/shell/jobs/a/stop`.
- mutation in flight disables controls.
- error from backend shown inline.

- [ ] **Step 2: Run tests to verify fail**

Run dashboard vitest for `ShellJobsCard.test.tsx`. Expected fail because buttons/title/client missing.

- [ ] **Step 3: Implement titles + controls**

`page.tsx`: `title: "Shell Jobs"`.
`ShellJobs.tsx`: `DashboardHeader label="Shell Jobs"`.
`ShellJobsCard.tsx`: `CardTitle>Shell Jobs</CardTitle>`; add Start/Stop/Restart buttons; Stop uses existing stop; Start + Restart use shadcn `AlertDialog` confirmation; no `window.confirm`.
`shell-jobs-client.ts`: `restartJob(id)` POST `/api/shell/jobs/${id}/restart`.

- [ ] **Step 4: Run frontend checks**

Run `pnpm --filter eling-dashboard exec tsc --noEmit`.
Run dashboard vitest for `ShellJobsCard.test.tsx`. Expected PASS.

### Task 2: Backend restart endpoint

**Files:**
- Modify: `src/backend/Eling.Backend/Endpoints/ShellEndpoints.cs`
- Test: `tests/Eling.Backend.Tests/ShellJobEndpointTests.cs`

**Interfaces:**
- Consumes: `ShellJobStore.Get`, `ShellJobStore.List`, `ShellGuard.Validate`, `ShellJobLauncher.Start`.
- Produces: `POST /api/shell/jobs/{id}/restart`.
- `ShellGuard` injected into `MapShellEndpoints` route or `ShellEndpoints`; `ShellJobLauncher` injected route.
- `ShellJobStore` existing remains unchanged.

- [ ] **Step 1: Write failing backend tests**

Add tests:
- unknown id restart -> 404.
- running job restart -> 200; the live child is killed, the old record is `Stopped` with `stopReason = "restarted"`, and a second record runs the same command (2026-12-15 amendment).
- stopped job restart -> 200; stored `command` + `workingDirectory` reused; new id; old record unchanged.
- shell disabled -> `shell_disabled` result; no new record.
- blocked command policy added after original job -> `command_blocked`; no new record.
- working directory no longer exists -> `not_found`; no new record.
- outside allowed directory -> `sandbox_violation`; no new record.
- launcher Lost -> chosen error code; no claim of running.

- [ ] **Step 2: Run tests to verify fail**

Run `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpointTests`. Expected fail because route missing.

- [ ] **Step 3: Implement `POST /jobs/{id}/restart`**

Flow:
1. Find job; 404 if missing.
2. If `Status == ShellJobStatus.Running`: verify the pid identity, kill the tree, wait briefly, mark the record `Stopped`/`restarted`, then continue (amended 2026-12-15; no 409).
3. Re-read latest record immediately before launching.
4. `ShellGuard.Validate(record.Command, record.WorkingDirectory)`; return existing `ShellGuard.ErrorEnvelope` shape or `Results.Json` with matching status. Prefer `Results.Json(new { ok=false, error, code }, statusCode: 409)` for user policy; 400 for invalid_argument/not_found/sandbox; 503 for shell_disabled.
5. `ShellJobLauncher.Start(validation.Directory is not null ? record.Command : record.Command, validation.Directory ?? record.WorkingDirectory)`; actually `validation.Directory` is resolved full path; use it.
6. If new record `Status == ShellJobStatus.Lost`, return error; don't pretend restarted.
7. Return `Results.Ok(newRecord)` or matching existing job shape.
8. Do not mutate old record.

- [ ] **Step 4: Run backend tests**

Run `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpointTests`. Expected PASS.

### Task 3: Verify whole feature

- [ ] Run `pnpm --filter eling-dashboard exec tsc --noEmit`.
- [ ] Run dashboard tests for `shell-jobs`.
- [ ] Run `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJob`.
- [ ] Run ESLint for shell-jobs files.
- [ ] Browser verify on 4427: title `Shell Jobs`; Start cancel/confirm; Stop; Restart cancel/confirm; no console errors; keyboard accessible; mobile no overflow.
- [ ] Apply antislop DURING checklist; no dead controls; no em dash in user-facing copy added; no claims without evidence.
- [ ] Do not claim done until commands above pass and output inspected.
