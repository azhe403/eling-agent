# Shell Job Auto Start Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Docker-style restart policies per shell job, enforced by an owner-host supervisor and settable from the Shell Jobs page.

**Architecture:** `ShellJobRestartPolicy` on the existing registry record; `ShellJobSupervisor` reconciles every 2 s in owner mode; `ShellJobLauncher` can relaunch in place; `PUT /api/shell/jobs/{id}/policy`; a dashboard `Select` plus a row badge.

**Tech Stack:** .NET 10 Minimal APIs, xUnit, Next.js dashboard, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-15-shell-job-autostart-design.md`

## Global Constraints

- One layer per commit, via an isolated temp index (`GIT_INDEX_FILE` under `.git`) with a green commit lease; release the lease right after each commit; `commit_wait` on a foreign lease, never bypass.
- `CHANGELOG.md` stays out of commits while it carries foreign edits.
- No absolute machine paths, no secret values in answers or logs.
- Test-after-code is the workspace rule: code first, then the tests, then the filtered suite.
- Only filtered suites: `dotnet test ... --filter FullyQualifiedName~Shell -p:ElingOutputRoot=.bin-verify` and `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`.
- Do not touch other sessions' files; the shared index is foreign property until the lease is green and it is empty.

## Review Focus

1. A manual stop must never be undone by `Always`/`UnlessStopped` in the same run, but `Always` starts again at the next Eling start.
2. Adoption must not spawn a second process for a job that is already running.
3. `OnFailure` with exit code 0 must not restart; a `Lost` job (unknown code) counts as failure.
4. Backoff must grow and reset after a healthy run, never busy-loop.
5. A policy restart must keep the same job id, log (appended), environment and tag.
6. Policy changes must apply to running and stopped jobs.

---

### Task 1: Backend model, in-place relaunch and supervisor

**Files:**
- Create: `src/backend/Eling.Core/Shell/ShellJobRestartPolicy.cs`
- Modify: `src/backend/Eling.Core/Shell/ShellJobRecord.cs`
- Modify: `src/backend/Eling.Backend/Shell/ShellJobLauncher.cs`
- Create: `src/backend/Eling.Backend/Shell/ShellJobSupervisor.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobSupervisorTests.cs`

**Interfaces:**
- Produces: `enum ShellJobRestartPolicy { Off, Always, UnlessStopped, OnFailure }`; `ShellJobRecord.RestartPolicy`; `ShellJobLauncher.Start(command, directory, environment, tag, restartOf = null, appendLog = false)`; `ShellJobSupervisor.Start()/Dispose()`, `internal void ReconcileOnce()`.

- [ ] **Step 1: model** - enum plus `RestartPolicy` init property defaulting to `Off`.
- [ ] **Step 2: launcher** - optional `restartOf`: update the record after launch instead of adding; `appendLog` writes `>>` in the generated script.
- [ ] **Step 3: supervisor** - 2 s `PeriodicTimer`; `ReconcileOne` per policy as in the spec; backoff dictionary; guard revalidation before relaunch.
- [ ] **Step 4: tests** - temp store plus real launcher, short commands; drive `ReconcileOnce()` twice or more; `Always` starts, `UnlessStopped` skips after manual stop, `Always` starts at the next host start, `OnFailure` restarts only non-zero, adoption of a running job, backoff grows.
- [ ] **Step 5: run** - `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobSupervisor -p:ElingOutputRoot=.bin-verify`.

### Task 2: API

**Files:**
- Modify: `src/backend/Eling.Backend/Endpoints/ShellEndpoints.cs`
- Test: `tests/Eling.Backend.Tests/ShellJobEndpointTests.cs`

**Interfaces:**
- Produces: `PUT /api/shell/jobs/{id}/policy`, body `{ "policy": "Always" }`.

- [ ] **Step 1: endpoint** - update under the store lock, return the record; `KeyNotFoundException` 404; invalid enum 400.
- [ ] **Step 2: tests** - set then get, unknown id 404, invalid name 400.
- [ ] **Step 3: run** - `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpoint -p:ElingOutputRoot=.bin-verify`.

### Task 3: Dashboard

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/shell-jobs-client.ts`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.tsx`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`

**Interfaces:**
- Consumes: `PUT /api/shell/jobs/{id}/policy`.
- Produces: `setJobPolicy(id, policy)`; a `Select` in the toolbar; a policy badge per row.

- [ ] **Step 1: client + UI** - `restartPolicy` on the TS record; `Select` disabled without a selection or while busy; badge when not `Off`.
- [ ] **Step 2: tests** - selecting a policy calls the endpoint; badge renders; disabled without a selection.
- [ ] **Step 3: run** - `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs`, `tsc --noEmit`, `eslint`.

### Task 4: Docs

- [ ] Spec, plan and the `CHANGELOG.md` entry (working tree only) shipped in the docs commit.
