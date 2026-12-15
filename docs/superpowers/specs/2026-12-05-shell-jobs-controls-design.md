# Shell Jobs Controls Design

**Date:** 2026-12-05
**Status:** Approved short design

## Intent

Make the Shell Jobs page clearer and let users control already-known jobs without starting arbitrary commands from the dashboard.

## Goals

- Rename all visible Shell Jobs titles to `Shell Jobs`, including browser/page title, header, and card title.
- Add **Start**, **Stop**, and **Restart** controls for shell jobs.
- Start and Restart rerun an existing selected job's stored `command` and `workingDirectory`.
- Keep no-create-route: no dashboard arbitrary command form, no command editing, no auto-restart, no process pause/resume.
- Keep UI safety consistent with repo standards: confirmations use shadcn `AlertDialog`, never `window.confirm`, keyboard-accessible controls, loading/error handling, existing empty/loading/error states.

## Approaches considered

1. **Dashboard arbitrary create route** — rejected. It would expose a second RCE-equivalent surface.
2. **Rerun selected existing job** — chosen. No new command is introduced; existing ShellGuard rules still apply.
3. **Stop + Restart only** — rejected by user. User explicitly asked for Start, Stop, Restart.

## Design

### Titles

Set browser/page title, `DashboardHeader`, and `CardTitle` to `Shell Jobs`. Remove `Background` and `Eling Dev -` prefixes from visible titles.

### Controls

- **Start**: enabled only when selected job status is not `Running`. Calls `POST /api/shell/jobs/{id}/restart`. Requires confirmation because side effects can repeat.
- **Stop**: enabled only when selected job status is `Running`. Calls existing `POST /api/shell/jobs/{id}/stop`.
- **Restart**: enabled for any selected job. Calls `POST /api/shell/jobs/{id}/restart`. A running job is stopped first (see the 2026-12-15 amendment). Requires confirmation because side effects can repeat.
- Disable controls while a mutation is in flight and show inline error state.

Start and Restart are separate UI labels for the same underlying safe rerun-existing-job action, but the user asked for three buttons. `Start` can call the same backend restart endpoint as `Restart`; no new command creation is added.

### Backend

Add `POST /jobs/{id}/restart`.

- Find existing job by id; 404 when unknown.
- A `Running` job is stopped first, never refused (2026-12-15 amendment): verify the recorded pid, kill the whole tree, wait briefly, then mark the old record `Stopped` with `stopReason = "restarted"`.
- Re-read stored `command` and `workingDirectory`.
- Re-run `ShellGuard` checks; a job that would now be blocked, disabled, outside allowed directories, or unsafe is rejected.
- Use `ShellJobLauncher.Start`.
- Create a new `ShellJobRecord`; the old record keeps its identity and is only marked stopped.
- Keep no HTTP create route for arbitrary commands.

### Confirmation

Use shadcn `AlertDialog` for Start and Restart. Text must say the stored command will run again and side effects can repeat. Stop does not reverse prior side effects.

## Non-goals

No pre-push change, no unrelated Shell Jobs layout changes, no shell config change, no persistence schema change.

## Amendment: directory boundary is not rechecked on Start/Restart

Supersedes the Backend rule above that a restart is rejected when the job's directory is "outside allowed directories".

A job is accepted once, when `shell_job_start` creates it, against the root of the session that created it. The dashboard process has a different root, so rechecking the boundary there refused jobs that were valid (a `wails dev` job from another workspace failed with `sandbox_violation` from the dashboard). The registry does not record the creating session's root, so the boundary cannot be rechecked against the right root.

Decision (user, 2026-12-06): `POST /api/shell/jobs/{id}/restart` calls `ShellGuard.Validate(command, workingDirectory, enforceDirectoryBoundary: false)`. Every other gate still applies on a restart: blank command (`invalid_argument`), shell disabled (`shell_disabled`), root guardrail (`guardrail_violation`), blocked command patterns (`command_blocked`), and the directory must still exist (`not_found`). New commands (`shell_execute`, `shell_job_start`) keep the default `enforceDirectoryBoundary: true`.

Cost: if the allowed directories are narrowed later to forbid a folder, a job already in that folder can still be restarted from the dashboard. Tests: `ShellGuardTests` (`OutsideDirectory_IsAllowedWhenTheBoundaryIsNotEnforced`, `WithoutTheBoundary_EveryOtherGateStillApplies`, `WithoutTheBoundary_ADisabledShellIsStillRefused`) and `ShellJobEndpointTests.Restart_JobFromAnotherWorkspace_IsNotRefusedForItsDirectory`, which replaced `Restart_OutsideAllowedDirectory_IsSandboxViolation_NoNewRecord`.

## Amendment: Restart works on a running job (2026-12-15)

Supersedes the rule that Restart applies only to non-running jobs and answers 409.

Decision (lead, 2026-12-15): `POST /api/shell/jobs/{id}/restart` on a `Running` job stops it first instead of refusing: `ShellProcessProbe` verifies the recorded pid, `KillTree` terminates the whole tree, the route waits up to 5 s for the pid to exit, the old record becomes `Stopped` with `stopReason = "restarted"`, and a new job starts with the stored command, environment and tag. The update is unconditional after the kill because the store reconciles the killed pid to `Lost` before the mutation body runs, and the stop was ours.

The dashboard enables `Restart` for a running job and the confirmation says the running process is stopped first. `Start` stays non-running only; `Stop` stays running only.

Shipped in `43ab852` (backend, `ShellJobEndpointTests.Restart_RunningJob_StopsItFirstThenStartsANewOne`) and `5222387` (dashboard, `ShellJobsCard.test.tsx`).

## Shipped deltas

Implemented in the main checkout on `main`. No auto-commit; user controls commits.

### Titles shipped

- `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/page.tsx`: `metadata.title = "Shell Jobs"`, no `Eling Dev -` prefix, no `Background`, no `pageTitle`. The page remains a Server Component with `metadata` exported once and `Suspense` around the client component.
- `ShellJobs.tsx`: `DashboardHeader label="Shell Jobs"`.
- `ShellJobsCard.tsx`: `CardTitle>Shell Jobs</CardTitle>`, `Background shell jobs` removed.

### Controls shipped

- `ShellJobsCard.tsx`: three buttons in the selected-job toolbar. Start enabled when `selected.status !== "Running"`; Stop enabled when `selected.status === "Running"`; Restart enabled when `selected.status !== "Running"`; all disabled when no selection or `busy`; `busy` disables controls while a mutation is in flight; inline error uses existing `role="alert"`. No `window.confirm`.
- Start and Restart use shadcn `AlertDialog`. Trigger `Start` / `Restart`, cancel `Cancel`, action `Confirm`. Confirmation text says the stored command will run again and side effects can repeat, and that it does not reverse prior side effects. `event.preventDefault()` keeps the dialog from auto-closing before the action; `setConfirmAction(null)` then runs the mutation.
- `shell-jobs-client.ts`: `restartJob(id)` `POST /api/shell/jobs/{id}/restart`; `startJob = restartJob`; Stop uses existing `stopJob`. No arbitrary command creation.
- `restartJob` returns the created `ShellJobRecord`; after success `refresh()` reloads the list; errors are shown inline.

### Backend shipped

- `ShellEndpoints.cs`: `POST /api/shell/jobs/{id}/restart`, no create route. Find job; 404 unknown; 409 already `Running`; re-read latest immediately before launching; `ShellGuard.Validate(current.Command, current.WorkingDirectory)`; reject `shell_disabled`, `invalid_argument`, `not_found`, `sandbox_violation`, `guardrail_violation`, `command_blocked`; `ShellJobLauncher.Start(current.Command, validation.Directory ?? current.WorkingDirectory)`; if launched `Status == ShellJobStatus.Lost` return 500 `internal_error`, never claim restarted; `Results.Ok(launched)`; old record untouched; new `ShellJobRecord` with new id. `ShellGuard` and `ShellJobLauncher` resolved from DI.
- HTTP status mapping: `shell_disabled` -> 503; `invalid_argument` / `not_found` / `sandbox_violation` -> 400; `guardrail_violation` / `command_blocked` -> 409; unknown id -> 404; already running -> 409; launcher `Lost` -> 500; `IOException` / `UnauthorizedAccessException` -> 500 `Problem`. `ApiEnvelopeMiddleware` rewrites non-2xx to `{ code, message, data }`; `code` is set via `ApiEnvelopeMiddleware.ErrorCodeItem`, message via `message`. `ShellGuard.ErrorEnvelope` `{ ok:false, error, code }` shape is for MCP `shell_job_start`, not this REST route.
- `CHANGELOG.md` `[Unreleased]` records the feature.

### Verification

- `pnpm --filter eling-dashboard exec tsc --noEmit`: clean.
- `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`: 31/31 passed (includes Start/Stop/Restart disabled-state, confirmation cancel/confirm, mutation-in-flight, inline error, `Shell Jobs` title).
- `pnpm --filter eling-dashboard exec eslint src/app/dashboard/shell-jobs`: clean.
- `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpoint --artifacts-path .bin-test`: 24/24 passed.
- `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJob --artifacts-path .bin-test`: 85/85 passed.
- Frontend tests for page-title/header in the plan were satisfied in `ShellJobsCard.test.tsx`; `page.tsx` `metadata.title = "Shell Jobs"` inspected.
- Browser verification on 4427 (live dashboard owner, agent-opened tab, closed afterward): title `Shell Jobs`, no `Background shell jobs`, no `Eling Dev -`; header `Shell Jobs`, card `Shell Jobs`; Start/Stop/Restart present; with no selection Start/Stop/Restart disabled; selecting a `Stopped` job enables Start + Restart and keeps Stop disabled; clicking Start opens shadcn `AlertDialog` `Start job?` with `The stored command will run again and side effects can repeat. Starting a known job does not reverse prior side effects.`, `Cancel` + `Confirm`; clicking Cancel closes without restarting; no console errors in snapshot. Stop on non-running disabled. NOT performed live: clicking Confirm to actually restart a job, Stop on a running job, mobile breakpoint click-through, keyboard-only full pass. Backend restart route is covered by `ShellJobEndpointTests`.
- Launcher-`Lost` for restart is handled in code (`ShellJobLauncher` already returns `Lost`; endpoint returns 500; existing `ShellJobLauncherTests.LaunchFailure_MarksRecordLost` pins launcher behavior); no dedicated endpoint test forces a `Lost` launch.

### Rulings

- no auto-commit, no worktree, work in main checkout.
- `page.tsx` uses `metadata.title = "Shell Jobs"` rather than `pageTitle("Shell Jobs")` to honor no `Eling Dev -` prefix.
- REST restart uses `ApiEnvelopeMiddleware` `code`/`message` envelope, not raw `ShellGuard.ErrorEnvelope`, because the dashboard `apiFetch` unwraps `{ code, message, data }`.
- `startJob = restartJob`; Start and Restart share `POST /api/shell/jobs/{id}/restart`; no arbitrary create route.
