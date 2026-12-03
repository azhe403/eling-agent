# Shell Background Jobs Design Specification

- **Date:** 2026-11-30
- **Status:** Proposed (awaiting user review)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`, `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-09-11-eling-shell-execute-design.md`. Every security decision there — disabled-by-default, five ordered gates, working-directory boundary, root guardrail, blocked commands — is inherited unchanged. This spec reverses only that document's `Background jobs and daemons` non-goal, and leaves `shell_execute` itself intact.

---

## 1. Overview & Scope

Eling can run a shell command today, but only as one synchronous call bounded by a ten-minute timeout. Anything longer is killed with the process tree, and its output disappears with the call. This spec adds a second, long-running path: a job is launched as a detached OS process, its output is written directly to a log file by the operating system, and its metadata lives in a file-backed registry that survives a backend restart. The agent can start, list, inspect, tail and stop jobs through MCP tools; the dashboard can list, inspect, tail and stop them through REST endpoints on a dedicated monitoring page at `/dashboard/shell-jobs`.

The driving case is a local dev server or build that must outlive the calling tool invocation, plus the need to watch its log without re-running it. The central constraint is that the backend is an MCP stdio server that exits when stdin reaches EOF, so a job owned by an in-memory registry or a live output pipe cannot be long-running in any useful sense.

### 1.1 In scope (this phase)

**Core model (`Eling.Core.Shell`)**

- `ShellJobStatus` enum with exactly four values: `Running`, `Exited`, `Stopped`, `Lost`.
- `ShellJobRecord`: `Id`, `Command`, `WorkingDirectory`, `Pid`, `ProcessStartTicks`, `Status`, `StartedAt`, `FinishedAt`, `ExitCode` (nullable), `LogPath`, `ExitCodePath`, `StopReason`.
- `ShellJobLogTail`: `JobId`, `Lines`, `Truncated`, `Status` — the shared read shape used by both the MCP tool and the REST endpoint.

**Job engine (`Eling.Backend.Shell`)**

- `ShellJobStore`: file-backed registry at `<user-scope>/shell-jobs/registry.json`, atomic temp-then-move writes, stamp-based reload like `ShellConfigStore`, a private gate for process-local serialization, and a cross-process lock file held across each read-modify-write. Multiple Eling processes share the file; no process owns an authoritative in-memory list, and an atomic rename alone is not enough — without the lock, one process's stop could be overwritten by another's start.
- Retention applied on every load: every `Running` record is kept, regardless of count. Finished records older than 7 days are removed together with their log and exit files, then only the newest 50 finished records are kept. A start is never refused for reaching the cap: it bounds retained finished history, not live jobs. Both constants live in the store, not in `shell-config.json`.
- Reconciliation on every load: for each `Running` record, `ShellProcessProbe` checks the pid and compares process start ticks. When the pid is gone or reused, the store reads `<id>.exit`: a present code becomes `Exited` with that code, an absent file becomes `Lost` with a null code; `FinishedAt` is stamped in both cases. A still-live pid is left alone.
- `ShellProcessProbe`: cross-platform liveness check and whole-process-tree termination by pid; never accepts an arbitrary pid from a caller, only one taken from a stored record.
- `ShellJobLauncher`: starts the platform shell with the recorded command and working directory, redirects stdout and stderr into `<user-scope>/shell-jobs/<id>.log` through OS-level file handles, and applies platform detach flags so the process is not killed when the backend exits. It wraps the command so the launched shell writes its own exit status to `<id>.exit` when the command finishes — that sidecar is how an exit code survives a backend restart without an in-process monitor. It returns the pid, process start ticks, log path and exit path.
- `ShellGuard`: extraction of the five ordered gates currently inline in `ShellTools.ExecuteAsync`, called unchanged by both `shell_execute` and `shell_job_start`. Gate order and error codes are pinned by a parity test; `shell_execute`'s observable behavior does not change.

**MCP tools (all in `ToolCatalog.DiagnosticsGroup`)**

- `shell_job_start(command, workingDirectory?)` — returns `{ ok: true, jobId, pid, status, logPath }`; failure codes are the same as `shell_execute` (§3.3). No timeout parameter: long-running is the point.
- `shell_job_list()` — returns the reconciled records, newest first.
- `shell_job_log(jobId, tail?, maxBytes?)` — returns `ShellJobLogTail`; `tail` clamped to `[1, 2000]` with default 200, `maxBytes` clamped to `[1024, 1048576]` with the `ShellConfig.MaxOutputBytes` default.
- `shell_job_stop(jobId)` — stops the whole tree, returns the updated record.
- Registration entries in `ToolCatalog`, descriptions in `ServerInstructions`, and default-enabled entries in the tool-policy template.

**REST endpoints (all under `/api/shell`, same loopback protection as the config routes)**

- `GET /api/shell/jobs` — reconciled records, newest first.
- `GET /api/shell/jobs/{id}` — one record; 404 when unknown.
- `GET /api/shell/jobs/{id}/log?tail=&maxBytes=` — `ShellJobLogTail`; 404 when unknown.
- `POST /api/shell/jobs/{id}/stop` — stops the tree; 404 when unknown, 409 when the job is already finished.
- `DELETE /api/shell/jobs/{id}` — forgets the record and deletes its log; 409 while the job is still running.

**Dashboard (`/dashboard/shell-jobs`)**

- A dedicated monitoring page with its own top-level sidebar item, separate from the existing configuration page at `/dashboard/shell`: `app/dashboard/shell-jobs/page.tsx` (server component with metadata, following the `page.tsx` / client-component split used by the Shell page) plus `ShellJobs.tsx` and `ShellJobsCard.tsx`.
- `ShellJobsCard`: a job table (command, status badge, pid, started at, elapsed, log size), a stop button, a forget button, and a log viewer that polls the tail endpoint about once per second while a job is selected, with autoscroll and an explicit pause control. Starting a job stays in chat via `shell_job_start`; no start form is exposed in the dashboard (§1.2).
- Navigation: a new top-level `Shell Jobs` entry is added to `navMain` in `components/app-sidebar.tsx`, immediately after `Shell`, with its own icon. The route is `/dashboard/shell-jobs` (a sibling of `/dashboard/shell`, not a child): the nav's active check treats `/dashboard/shell` as active for anything under `/dashboard/shell/`, so nesting the page there would light both menus at once. A sibling route keeps the two items genuinely separate.

**Tests**

- `ShellJobStoreTests`: registry round-trip, atomic write failure leaving the old file intact, the cross-process lock serializing two concurrent mutations, retention boundary (running records survive past 50, oldest finished evicted first), reconciliation of a live pid, a dead pid with an exit file, a dead pid without one, and a reused pid (faked clock and probe).
- `ShellProcessProbeTests`: liveness and tree termination against a spawned test process, plus refusal of an unrecorded pid.
- `ShellJobLauncherTests`: log file created before the command runs, command and working directory passed through, detach flags applied on Windows, exit file written by the launched shell after a nonzero exit.
- `ShellGuardTests`: all five gates in the documented order, and parity with `shell_execute` for the same inputs.
- `ShellJobEndpointTests`: list, get, tail, stop, forget, 404 and 409 cases.
- `ShellJobToolTests`: start returns an id, list/log/stop shapes, disabled and blocked commands refused.
- Dashboard: a component test for the job table and log polling, plus `pnpm --filter eling-dashboard exec tsc --noEmit` (never a production build while the dev server is on 4427).

### 1.2 Out of scope (this phase)

- **Interactive input / PTY sessions.** Rejected because a detached process has no live pipe from the backend; adding stdin would reintroduce the exact lifetime coupling this spec removes. A job can be stopped and restarted with a new command instead.
- **Exit status when the launched shell itself is killed before it can write its exit file** (power loss, an external kill of the shell). The record becomes `Lost` with a null code because there is no in-process monitor to recover it. A normal command completion writes `<id>.exit` and reconciles to `Exited` with the real code even across a backend restart.
- **Starting jobs from the dashboard / an HTTP create route.** The user asked the dashboard to monitor logs, and an HTTP start route would add a second RCE-equivalent surface reachable from a browser. Jobs start only through `shell_job_start`; the REST surface is read-only plus stop/forget (§3.5).
- **Automatic restart of lost jobs.** Rejected because silently re-running a long command can duplicate side effects (deploys, migrations). A lost job is a visible status and the caller starts a new one.
- **Log streaming over server-sent events.** Left out of the first phase and added later (see 4.3): the detached process writes a file, so there is no in-process pipe to broadcast from, and the stream reads that file on a short tick instead.
- **Configurable retention or log cap.** Rejected to avoid widening the hand-edited `shell-config.json` contract in the same change. The store's constants (§1.1) can be promoted to config in a separate design.
- **Cross-machine job visibility.** The registry is per-user-scope on one machine; a second machine sees nothing.
- **A `background` flag on `shell_execute`.** Rejected because one tool would then have two result shapes, and connected hosts may keep a cached tool schema after the change. A separate tool keeps the proven contract untouched.
- **Arbitrary-pid operations.** Rejected because the dashboard and MCP surfaces must never be able to kill a process that is not a recorded job. The pid is an internal field, never a parameter.

---

## 2. Approaches considered

**A — Detached process, disk registry, dedicated tools (chosen).** The job is owned by the OS, the log is written by the OS, and the registry is a shared file. It is the only option that makes "long running" true across backend restarts, which is what the user asked for. The cost is a process probe, pid-reuse disambiguation, a cross-process lock, and an exit file written by the launched shell instead of captured by the parent.

**B — In-process registry with the execution library owning the pipes.** Much less code: start a task, keep it in a dictionary, stream lines from its pipes. But the backend exits on stdin EOF, and both the task dictionary and the pipe readers die with it — the job is neither long-running nor monitorable after that point. Rejected as contrary to the requirement.

**C — A `background: true` parameter on `shell_execute`.** Fewer tool names, but it mixes a job id into a response that currently promises `exitCode`/`standardOutput`, complicates the shared gate's timeout semantics, and depends on connected hosts picking up the changed schema. Rejected in favor of four explicit tools.

All three would reuse the same five security gates (§3.3); the choice is about lifetime and surface, not about safety.

---

## 3. Architecture

### 3.1 Storage and lifecycle

`<user-scope>/shell-jobs/` holds `registry.json`, one `<id>.log` per job and one `<id>.exit` sidecar written by the launched shell. Writes use the same temp-then-move pattern as the other user-scope stores, so a crash cannot leave a half-written registry. A job record is created before the process starts (status `Running`, `ExitCode` null) so a crash between launch and persistence still leaves a traceable record; if the launcher then fails, the record is moved to `Lost` rather than deleted.

Because the dashboard-owning backend and each MCP stdio host are separate processes, every read-modify-write cycle takes `registry.json.lock` (exclusive create with a bounded retry) before reading the current file, and releases it after the atomic replace. A stale stamp alone cannot prevent two processes from each writing a full document based on the same snapshot, which would lose one of the two mutations.

Every read goes through `Load()`, which checks the file stamp, reconciles running pids, and applies retention. Reconciliation on read — not only on startup — matters because the dashboard owner may not be running when a backend process exits. A dead pid with an exit sidecar is `Exited` with that code; a dead pid without one is `Lost`.

### 3.2 Process launch and detachment

The launcher uses the same platform shell resolution as `shell_execute`. Output goes to file targets rather than pipe delegates, so the backend never holds the read end of a child's stdout. Platform detach flags keep the child out of the backend's process lifetime: on Windows the process is created detached in a new process group; on other platforms it is started in a new session. If the platform cannot guarantee detachment, startup fails with `internal_error` rather than silently returning a job that will die with the parent.

stdout and stderr are merged into one log file in arrival order; there is no per-line stream tag, because tagging would require the backend to own a pipe. The launcher wraps the user's command in a small platform-shell sequence that records its own final status to `<id>.exit` after the command returns. This keeps exit-code capture inside the detached process: no monitor task, no live pipe, and the code remains readable after a backend restart. The wrapper must not alter the command's exit status or its working directory; its quoting is a builder decision covered by the launcher tests.

### 3.3 Security gates

`ShellGuard` factors out the current inline checks without changing them: `invalid_argument` for a blank command, `shell_disabled`, `guardrail_violation`, `command_blocked`, then directory resolution (`not_found` / `invalid_argument` / `sandbox_violation`). Both tools call it before doing anything else, and a parity test feeds identical inputs to both paths. Background jobs get no exemption from the ten-minute cap's *policy* — they get no timeout at all, which is the deliberate difference; the boundary, guardrail and blocked-command rules apply exactly as written.

### 3.4 MCP contract

All four tools return camelCase JSON. `shell_job_start` and `shell_job_stop` return `{ ok: true, ... }` on success and the existing `{ ok: false, error, code }` envelope on failure. `shell_job_list` returns `{ jobs: ShellJobRecord[] }`. `shell_job_log` returns `ShellJobLogTail`. An unknown job id returns `not_found` (not an exception), so a stale id from a previous backend process is a normal result.

### 3.5 REST contract

Routes are mapped in `ShellEndpoints` onto the existing `/api/shell` group; the dashboard uses `apiFetch`, the same client as the config card. There is deliberately no create route: starting a job is an MCP-only capability (§1.2), so the HTTP surface cannot launch an arbitrary command. A tail response looks like:

```json
{
  "jobId": "01jm...",
  "status": "Running",
  "lines": ["...", "..."],
  "truncated": true
}
```

`truncated: true` means the requested `tail`/`maxBytes` window cut older lines, not that the job's log file was capped. Errors are 400 for invalid parameters, 404 for an unknown id, 409 for stop-on-finished or forget-while-running, and 500 for a store I/O failure — never a stale 200 with an empty list.

### 3.6 Dashboard

The jobs page follows the dashboard layout conventions: a server-component `page.tsx` exporting metadata, a client component under `DashboardHeader`, and the same `Card` primitives as the configuration page. `ShellJobsCard` uses a loading spinner, inline errors with no toast, disabled controls while a mutation is in flight, and optimistic refresh-on-failure. Because the page is dedicated, the job table and log viewer can use a wide master-detail layout instead of being squeezed under the config controls.

The log viewer polls only while a job is selected and while polling is not paused; selecting a running job loads its current tail immediately and keeps polling until it finishes, then fetches one final tail. Status badges use the four values from §1.1. Elapsed time for a `Running` job is computed client-side from `startedAt`.

### 3.7 Control after detachment

Detachment changes process parenting, not controllability. Every record stores the pid and process start ticks, and every stop path resolves the record first and verifies both values before signalling; a recycled pid therefore never receives a signal meant for an older job.

- **Stop from chat:** `shell_job_stop(jobId)` resolves the record, verifies the process identity, and terminates the whole tree.
- **Stop from the dashboard:** the job card's Stop button calls `POST /api/shell/jobs/{id}/stop` (§3.5) with the same behavior.
- **Stop outside Eling:** the pid is shown in the job table, so an operator may signal it directly with the platform's own process command. Eling does not restrict this.

A detached job has no stdin, so there is no graceful Ctrl+C or typed input: termination is a signal, not a cooperative shutdown. On Windows the launcher terminates the process and its descendants as a tree; on other platforms the job is a session leader, so a signal to the process group reaches its children. A descendant that deliberately detaches again can escape the tree — that is a known limit, not a guarantee.

Both stop paths re-read the record and re-check process identity immediately before signalling, which narrows the window between verification and termination but does not close it: a pid can still be recycled between those two calls. That residual TOCTOU window is accepted for this phase; a handle-based termination would be needed to remove it.

After a backend restart the registry still holds the pid and start ticks, so a live job remains stoppable. A job that died while the backend was down is reconciled from its exit sidecar to `Exited` with the recorded code, or to `Lost` if no sidecar exists (§3.1); stop returns 409 in both cases rather than guessing at a possibly foreign pid.

---

## 4. Implementation phases

| # | Phase | Verification |
|---|---|---|
| 1 | Core records and `ShellGuard` extraction | `ShellGuardTests` pass; `shell_execute` tests unchanged and green |
| 2 | `ShellJobStore`, cross-process lock, `ShellProcessProbe`, reconciliation (with exit sidecar) and retention | Store and probe tests pass with faked clock/probe; two-process write test passes |
| 3 | `ShellJobLauncher` with the exit-status wrapper and the four MCP tools, catalog and instructions | Launcher and tool tests pass; live start/tail/stop smoke test on Windows |
| 4 | REST endpoints wired into `/api/shell` | Endpoint tests pass including 404/409/500 cases |
| 5 | Dedicated `/dashboard/shell-jobs` page, `ShellJobsCard`, and a separate `Shell Jobs` menu item | Component test green; `tsc --noEmit` clean; manual poll/stop/forget check against the dev host |
| 6 | Docs, server instructions and full verification | Full backend suite green; no stale `§` references; spec updated with shipped deltas |

### 4.1 Shipped result (2026-11-30)

All six phases shipped. The backend landed as `bd6d219` (spec + plan), `66c1eaf` (shared gate), `5f46dbc` (registry/probe), `b539f50` (launcher + four MCP tools), `fa8ef67` (REST routes), `d323af2` (explicit reclaim after restart) and `0af0c32` (dashboard page).

Shipped surface: `shell_job_start/list/log/stop`; `GET /api/shell/jobs`, `GET /api/shell/jobs/{id}`, `GET /api/shell/jobs/{id}/log`, `POST /api/shell/jobs/{id}/stop`, `DELETE /api/shell/jobs/{id}`; dedicated `/dashboard/shell-jobs` page with its own top-level menu item.

Verification results: targeted shell suites 129/129 and 14/14 at Task 1, 14/14 at Task 2, 14/14 at Task 3, 9/9 at Task 4, 29/29 after the reclaim fix, component test 3/3 and `tsc --noEmit` clean at Task 5. Every commit's pre-commit hook ran the full backend suite green once the parallel checkout's own WIP was committed.

Two deviations from the plan, both driven by the Windows runtime: the launcher writes a `.cmd`/`.sh` script per job instead of nesting quoting in an argument vector, and every read of a job log or exit file uses `FileShare.ReadWrite` because the detached writer holds it open. Reclaim is explicit (`ShellJobStore.Reclaim()` on construction) and writes always re-read under the cross-process lock because filesystem mtime can repeat within one tick.

### 4.2 Dashboard layout revision (2026-12-01)

This supersedes the job table described in §1.1 and §3.6.

- The table is now a compact list in a 340px column: the command on the first line; status, PID and start time on the second. The log viewer takes the remaining width. Elapsed time and log size are not shown.
- The page fills the viewport (`h-dvh`). The job list and the log viewer scroll independently, and the document itself does not scroll.
- An `Auto scroll` switch in the log header controls following new output. Scrolling more than 24px above the bottom turns it off, reaching the bottom turns it on, and switching it on while scrolled up jumps to the newest line. Selecting a job turns it on. It is independent of `Pause`, which stops polling.
- A search box above the job list filters jobs by command, PID or status. A search box in the log header shows only matching lines, with a match count. Both are case-insensitive substring filters on the client; log search covers only the loaded tail (200 lines by default), not the whole log file.
- The job list refreshes every 2 seconds while the page is open, independent of `Pause` and of the selection, so jobs added, changed or removed by other processes appear without a reload. The next request is scheduled after the previous one settles. If the selected job disappears, the selection and its log are cleared. A failed list poll keeps the last list, shows its error, and clears it on the next success. Polling was chosen over an SSE topic because the store reconciles process state only when the registry is read: a process that dies without writing its exit file changes nothing on disk for a watcher to see.

Verification: `tsc --noEmit` and `eslint` on `shell-jobs` clean, component tests 10/10 (the live-list behavior is covered by tests against a mocked API; no job was started, stopped or removed in the browser to exercise it). In the browser at 1945x1112 the page had no document scroll and a selected job's log opened at its newest line. The browser tool could not scroll inside the log viewer, so the scroll-driven switching is covered only by a component test with stubbed scroll dimensions.

### 4.3 Sorting and live log stream (2026-12-03)

- **Sorting** follows `docs/sorting-standard.md`. The server orders the list: `GET /api/shell/jobs?sort=&order=` with the keys `name` (the command, the default, A to Z), `workspace`, `status` (Running, Exited, Stopped, Lost) and `started` (newest first when ascending). An unknown key or order falls back to the default instead of failing, a job with no workspace is last in both directions, and equal readings fall back to the command A to Z, then the workspace and the id. The page never re-sorts: it keeps the pair with `usePersistedState` (URL, then storage, then Name A to Z), writes `?sort=` and `?order=` only when they differ from the default, and refetches with them. The keys and the direction arrow are a segmented control directly under the list's search box. Each card also shows its workspace, the last folder of the job's working directory, and the list search matches it. The first version of this change sorted on the client with a different default and its own storage key; that did not follow the standard and was replaced.
- **Live log.** `GET /api/shell/jobs/{id}/stream?tail=` sends server-sent events: a first `reset` frame with the current tail, then frames with only new complete lines every 300 ms, then an `end` event when the job is no longer running. It reads the log with the byte offset of the `shell_job_log` reader, so an unfinished line is held back until it is complete. The stream is not in the OpenAPI document, answers 404 for an unknown job and 400 for a bad `tail`, and ends with `Forgotten` or `Unavailable` if the job is forgotten or its log disappears.
- **Dashboard.** A running job is followed over the stream and the viewer keeps the newest 2000 lines. Pause closes the stream and resuming opens a new one that starts from the current tail. A finished job never opens a stream: its log is fetched once, which also loads the final lines when a job ends while open. The list is still polled every 2 seconds and decides when a job has ended. This also fixes finished jobs showing an empty log when selected.
- **Proxy gotcha.** The stream must send `Cache-Control: no-cache, no-transform`. Without `no-transform` the dashboard's dev proxy gzips the response and holds it back, so the log stayed empty in the browser while curl without gzip worked. A test pins the header.

Verification: `tsc --noEmit` and `eslint` clean, 23 dashboard tests, 87 backend tests across the shell, convention and OpenAPI suites (including the sort rules and the stream). Against the running backend each key and an invalid value returned the expected order; in the browser the key buttons and the arrow wrote `?sort=` and `?order=`. In the browser through the dev proxy, selecting a running job showed its log. New lines arriving live were verified by the endpoint tests only, not in the browser.
---

## 5. Risks and open questions

- **Log files can grow without a hard write cap.** The store prunes records and deletes their logs after seven days, and the read path caps what is returned, but a job that writes continuously for days can consume disk before then. Accepted for this phase; a bounded writer would reintroduce a live pipe. Revisit if a real incident appears.
- **Pid reuse after a backend restart.** Store and compare process start ticks (using the existing process-start-time helper) so a recycled pid is marked `Lost` rather than mistaken for the original job.
- **Exit-status wrapper quoting.** The wrapper must preserve the user's command, exit status and working directory on both platforms. Launcher tests cover a nonzero exit; the Windows smoke test in phase 3 covers a real detached run.
- **Cross-process lock contention.** The lock is an exclusive OS file handle, which the operating system releases when a process dies, so there is no stale-lock TTL to manage. Acquisition uses a bounded retry; exhaustion is reported as `internal_error` rather than silently falling back to an unlocked write.
- **Detach flags are platform-specific.** The smoke test in phase 3 runs on Windows, which is the primary machine; a failure to detach must fail loudly rather than degrade to a parent-owned child.
- **Connected hosts may cache the tool list.** After adding four tools, an already-connected host may need to reconnect before they appear; this is a known behavior of the local relay and is a verification note, not a code defect.
- **The standing note to avoid using the Eling shell tool governs consumption, not development.** Verification in this plan uses the host-native shell, never the tool being built.
