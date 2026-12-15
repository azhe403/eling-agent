# Dashboard Dev Server as a Shell Job Design

- **Date:** 2026-12-10
- **Status:** Implemented in the working tree 2026-12-12 (commits deferred: the pre-commit suite has an unrelated failing test; live verification pending)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`
- **Extends:** `docs/superpowers/specs/2026-11-30-shell-background-jobs-design.md` (job engine) and the frontend dev reconcile loop in `src/backend/Eling.Backend/Bootstrap/FrontendDevSpawner.cs`.
- **Related:** `docs/superpowers/specs/2026-11-30-frontend-dev-restart-loop-noise-design.md`.
- **Amended 2026-12-12:** environment support for shell jobs (`ShellJobLauncher.Start(..., environment)`, the `<id>.env.json` sidecar and restart reusing it) landed in commit `e01c03f` while this design waited for review. `Tag` support on the record, launcher, restart endpoint and MCP projection was added from another session in this shared checkout. This design now covers only the flag and the shell-job process home.

---

## 1. Overview & Scope

### 1.1 Problem

In dev mode (`ELING_WATCH_DASHBOARD=1`) the dashboard's Next.js dev server on port 4427 is spawned and supervised by the backend itself: `FrontendDevSpawner` starts `pnpm dev:frontend` through CliWrap and keeps its `Task`, root pid, start time and grace-window state in process memory. Three consequences follow:

1. A backend restart loses the supervisor's state. The next generation can only probe the port, not adopt the process it started, so its grace window, silent-probe streak and failure backoff all restart from zero.
2. Where the backend's process tree is reaped (for example a parent job object with `KILL_ON_JOB_CLOSE`, as DevRelay creates), the dev server dies together with the backend even though it is a long-running process that has nothing to do with the backend's lifetime.
3. `pnpm` output is interleaved into the backend log. It cannot be tailed from the Shell Jobs page, and there is no per-job log file, stop button or restart control for it.

The shell job engine already solves exactly the lifecycle half of this: a file-backed registry that survives a backend restart, pid + start-ticks identity, a log file written by the OS, `stop`/`restart`/`forget`, an SSE log stream and a dashboard page. What it does not have is a health check (is port 4427 listening and answering?), which is the half `FrontendReconcile` already owns.

### 1.2 Goal

Move the *process home* of the dashboard dev server to the shell job engine while keeping `FrontendReconcile` as the health policy. A flag selects the old or the new home so the behaviour can be reverted without reverting code.

### 1.3 In scope

- A flag, `ELING_DASHBOARD_SPAWNER`, with values `shell-job` (default) and `backend`, read once per reconcile loop. Unknown or empty values fall back to the default.
- A small seam inside `FrontendDevSpawner`: `IFrontendProcessHome`, with a CliWrap implementation (today's behaviour, unchanged) and a shell-job implementation.
- Adoption of an existing dashboard job after a backend restart: the loop finds the newest live job with a dashboard tag and the current repo root, and treats its persisted `StartedAt` as the grace-window origin.
- An optional `Tag` field on `ShellJobRecord` (see §3.4). Environment support on `ShellJobLauncher.Start` already exists and is reused (§3.5).
- Unit tests for the flag, the shell-job home and the unchanged decision policy.

### 1.4 Out of scope

- **The static dashboard export served by the backend in production/staging.** It stays in the backend HTTP host: UI, `/api`, SSE and the dashboard-owner lease are one origin in one process, and a separate static server would need a proxy while still having no data to show when the backend is down.
- **Escaping a parent job object.** DevRelay assigns the backend to a `KILL_ON_JOB_CLOSE` job and kills the backend's process tree on restart; a shell job started by the backend inherits that job. This design does not change job-object membership (see §6).
- **ShellGuard policy for the internal start.** The loop starts the dev server the way the backend does today (directly, through the launcher, not through the user-facing guard). Manual restart from the Shell Jobs page keeps enforcing the guard.
- **Showing `Tag` in the dashboard.** The field is persisted and returned by the existing record serialization; no UI change in this phase.
- **Automatic restart of arbitrary shell jobs.** Only the dashboard loop restarts its own job; the shell engine keeps its "no automatic restart" rule.

---

## 2. Approaches considered

**A. Full shell-job ownership without the reconcile loop.** The dashboard dev server is started once as a shell job (loop or user), and nothing supervises port 4427 any more.
Rejected: it loses the health check and the auto-restart on a hung frontend, which are the parts that make the current dev experience reliable (`SilentProbeThreshold`, startup grace, backoff, port-free wait). The user's ask is to move the spawn, not to drop supervision.

**B. Keep the reconcile loop, replace only the process home (chosen).** `FrontendReconcile` keeps deciding `None`/`Start`/`Restart` from the port probe; start/stop/adopt go through `ShellJobLauncher`/`ShellJobStore` instead of CliWrap. The legacy home stays available behind the flag.

**C. Fix only the ownership at the relay level, no shell job.** Remove the frontend tree from DevRelay's kill-on-close job and stop tree-killing it on restart.
Not chosen: it addresses survival but gives no log file, no stop/restart control, no registry and no adoption state; the user asked for the job-management benefits.

**D. Run the production static dashboard as a shell job.**
Rejected for the reasons in §1.4.

---

## 3. Design

### 3.1 The flag

`ELING_DASHBOARD_SPAWNER`, resolved by a pure method next to `FrontendReconcile.IsWatchEnabled`:

```csharp
internal enum FrontendSpawner { ShellJob, Backend }

public static FrontendSpawner ResolveSpawner(string? raw) =>
    raw?.Trim().ToLowerInvariant() == "backend"
        ? FrontendSpawner.Backend
        : FrontendSpawner.ShellJob;
```

- Default is `shell-job`: the move is the point of this change.
- `ELING_DASHBOARD_SPAWNER=backend` restores the exact pre-change path (the CliWrap home).
- The value is logged once per loop at INFO: `Frontend dev spawner: {Spawner}`.
- It is read when the loop starts; changing it needs a backend restart. `ELING_WATCH_DASHBOARD` remains the on/off switch for the whole dev-mode supervision.

### 3.2 The process-home seam

Inside `FrontendDevSpawner`, the loop keeps `ConsecutiveFailures`, `ConsecutiveSilentProbes` and `RespondedSinceSpawn`; everything about the process itself moves behind:

```csharp
internal interface IFrontendProcessHome
{
    bool IsAlive { get; }              // the process we own is still running
    DateTimeOffset? StartedAt { get; } // grace-window origin, persisted where possible
    void Adopt();                     // reattach to an existing process after a host restart
    void Start(int backendPort, ILogger logger);
    void Stop(ILogger logger);        // kill the tree we own, if it is still alive
}
```

`IsStarting` reads `home.StartedAt` instead of `session.SpawnedAt`; `childAlive` reads `home.IsAlive`. The rest of the round (probe, `FrontendReconcile.Decide`, silent streak, port-owner kill fallback, port-free wait, backoff) is unchanged except for the hard restart in §3.8.

**Legacy home (`CliWrapFrontendProcessHome`).** Owns the current `Task? Running` and `int? RootProcessId`; `Start` is today's `StartFrontend` body, `Stop` is today's `KillOwnSpawn`, `Adopt` is a no-op, `StartedAt` is set on `Start`. Behaviour must be bit-for-bit the same as before the change; this is the revert path. It deliberately ignores a `dashboard-dev` job left running by a previous shell-job run: the port probe already describes that server, and stopping a job the user may have started on tag would be surprising (call).

**Shell-job home (`ShellJobFrontendProcessHome`).** Constructed with `ShellJobStore`, `ShellJobLauncher`, `ShellProcessProbe`, the repo root and the command to run (default `pnpm dev:frontend`, so a test can substitute a short-lived command instead of the real dev server - call):

- `Adopt()`: take `store.List()`, keep `Tag == ShellJobFrontendProcessHome.DashboardTag`, `WorkingDirectory == repoRoot` (case-insensitive on Windows), `Status == Running`, newest `StartedAt` first, and require `probe.Check(pid, startTicks) == Live`. One is kept as the current job; none is fine. The store reconciles dead pids on read, so a stale `Running` row has already become `Lost`/`Exited` by the time it is seen. Adoption is idempotent, and the loop retries it whenever the tracked job is no longer alive, so a job restarted from the page is picked up again (call).
- `Start(backendPort)`: `launcher.Start("pnpm dev:frontend", repoRoot, tag: ShellJobFrontendProcessHome.DashboardTag, environment: { ELING_BACKEND_PORT = backendPort })`. A `Lost` result leaves no current job and the loop backs off as it does today.
- `Stop()`: re-read the record; when it is `Running` and the probe says `Live`, `probe.KillTree(pid)`, then `store.Update(id, r => r.Status == Running ? r with { Status = Stopped, FinishedAt = now, StopReason = "frontend-restart" } : r)`. Never signal a recycled pid (the same probe rule the shell tools use).
- `IsAlive`: current job is `Running` and the probe says `Live`.
- `StartedAt`: current job's `StartedAt` - persisted, so the grace window survives a backend restart instead of resetting.

The loop calls `home.Adopt(logger)` once before the first round, and again whenever the tracked job is no longer alive: it is idempotent, so a job restarted from the Shell Jobs page is picked up, and it is never adopted right after `Stop`, when the record is already `Stopped`. If the port already answers, `RespondedSinceSpawn = true` so a later silence is treated as a hang, not as a first compile.

On loop cancellation the home is **not** stopped: the dashboard keeps running when the backend exits, which is the point (the legacy child also survives a plain backend exit today).

### 3.3 Sequence after a backend restart

1. New backend starts, becomes dashboard owner, enters dev mode.
2. `ShellJobFrontendProcessHome.Adopt()` finds the running `dashboard-dev` job.
3. Round: port listening and answering -> `None`; the job is left alone.
4. If the job died meanwhile, the store reconciles it to `Exited`/`Lost`; the round sees the port free and `Start`s a new job.
5. If the job holds the port but is hung, the silent streak reaches the threshold and `Restart` stops the job and starts a replacement after the port is free.

### 3.4 `ShellJobRecord.Tag`

Add one optional field to the Core record:

```csharp
public string? Tag { get; init; }
```

- JSON-tolerant: old registry files deserialize with `null`, and old readers ignore the new property.
- Carried by the store unchanged; `ShellJobLauncher.Start` gains an optional `tag` parameter.
- The REST read shapes include it automatically because they serialize the record, and the chat-facing `ShellJobTools.WithOk` projection exposes `tag` too. No UI change is required in this phase.
- `POST /api/shell/jobs/{id}/restart` carries the record's `Tag` into the replacement record (one line plus a test); otherwise a user restart would orphan adoption (call).
- Constant: `ShellJobFrontendProcessHome.DashboardTag = "dashboard-dev"` on the backend home, its only consumer; the record carries it as a plain string, so `Eling.Core.Shell` needs no constant.

### 3.5 Environment on start (already available)

Commit `e01c03f` shipped the environment support this design needs: `ShellJobLauncher.Start` takes an optional environment map, applies it to the launched shell, and writes it to `<user-scope>/shell-jobs/<id>.env.json` (deliberately not a record property - a record field would show up in every REST/MCP answer). `POST /api/shell/jobs/{id}/restart` reads that sidecar, and `ShellJobStore.DeleteFiles` removes it with the log and exit file.

This design only uses it: the reconcile loop starts the dashboard job with `ELING_BACKEND_PORT` set, so the page's proxy target matches the backend that spawned it, and a restart keeps the value. No further change to the environment path is in scope.

### 3.6 Logging

- Backend log: spawner mode, adopted job id, started job id, stopped job id, and the existing health-check lines.
- `pnpm`/Next output moves out of the backend log into `<user-scope>/shell-jobs/<id>.log`, readable from the Shell Jobs page. This is an intended trade: the dev server stops polluting the backend log and gets its own tail.

### 3.7 Error handling

- Launch failure returns `Lost`; the loop records no current job, backs off with jitter and retries. No exception escapes.
- Store I/O failures surface through the loop's existing catch: one ERROR, backoff, next round.
- Port still bound after `Stop`: abort the respawn and retry next round (existing behaviour), with the job already marked stopped.
- Only the dashboard owner runs the loop, so two backends never supervise the same dashboard; adoption additionally filters by repo root.

### 3.8 Hard restart on a wedged server

A dev server can stay alive and answer 5xx forever - reproduced 2026-12-13 as a Turbopack fatal (`node process exited ... 0xc0000142`) while processing `globals.css`. The probe cannot tell that from a compile error, and it deliberately counts any answer as alive, so nothing restarts it.

Rule: after `FrontendReconcile.HardRestartAfterServerErrors` (3) consecutive rounds whose root probe answered 5xx, and when the home reports `IsWedged` (the tracked job's own log contains the Turbopack fatal marker), the round is forced to `Restart` and the restart is a *hard* one: once the port is free, the home's `ClearBuildCache` removes `src/frontend/Eling.Dashboard/.next` before the new job starts.

- The log signal is what keeps a normal compile error out: its 500 never carries the Turbopack fatal marker, so the rule never fires for it.
- The legacy home reports `IsWedged == false` and clears nothing, so the revert path is unchanged.
- The 5xx counter resets on any non-5xx answer and after a hard restart.
- `IFrontendProcessHome` gains `bool IsWedged(ILogger logger) => false;` and `void ClearBuildCache(ILogger logger) { }` as default interface members, overridden by the shell-job home.

### 3.9 Taking over an untracked port owner

The registry row can reconcile to `Lost` while the dev server's node tree survives (the recorded pid is the wrapper, not the tree), and a server can be started by hand. In both cases 4427 answers while no live tracked job owns it, so adoption cannot find it and the probe sees a healthy port.

Rule: when 4427 listens and answers and `home.IsAlive` is false for `FrontendReconcile.UntrackedOwnerTakeoverAfterRounds` (2) consecutive rounds, the round is forced to `Restart`: the existing port-owner kill removes the untracked tree, the port-free wait applies, the build cache is cleared when the answer was 5xx, and a fresh job starts.

- Two rounds keep a job handover (old owner dying, replacement starting) from being mistaken for an orphan.
- In dev mode the loop owns 4427, so a hand-started server is taken over by design.
- The home must report `TracksDetachedJob` (true only for the shell-job home); the legacy path keeps its behaviour.

### 3.10 Prewarming the entry route

Next.js compiles a route on its first request, so the first visit after a spawn pays for the compile. Once per spawn, when 4427 answers and the home tracks a detached job, the loop fires one background GET of `/dashboard` through a separate client (3-minute timeout, redirects allowed) and logs the outcome. It is fire-and-forget: a failed warm-up only means the first visit compiles the route instead. Other routes still compile on first use - warming all of them would cost far more CPU than it saves.

---

## 4. Testing

**Eling.Core.Tests**

- Registry round-trip keeps `Tag`; a registry file written without it loads with `null`.

**Eling.Backend.Tests**

- `FrontendReconcileTests` (existing file): `ResolveSpawner` - `"backend"` -> backend, `"shell-job"`, empty, null and garbage -> shell-job.
- `ShellJobFrontendProcessHomeTests`, following the temp user-scope pattern of `ShellJobStoreTests` and a fake probe:
  - adopt finds a live dashboard job and ignores finished, foreign-tag and foreign-directory rows;
  - start records a `dashboard-dev` job using a short-lived test command (the home takes the command as a parameter) and the environment reaches the child (the command writes the variable to its log);
  - stop kills a live job and marks it `Stopped`, does nothing for a gone pid, and never signals a recycled pid;
  - `StartedAt` comes from the record, not from the current process.
- `ShellJobEndpointTests`: restart carries `Tag` over to the replacement record. (The environment sidecar path is already covered by the existing launcher and endpoint tests.)
- The legacy home keeps passing the existing reconcile tests unchanged.

**Manual verification** (`pnpm dev:backend` or `dotnet run` from the repo):

1. With `ELING_WATCH_DASHBOARD=1 ELING_DASHBOARD_SPAWNER=shell-job`, the Shell Jobs page shows a `dashboard-dev` job whose log streams `next dev`, and 4427 serves.
2. Restart the backend host directly (not through a kill-on-close parent): the job stays `Running`, the new backend log says it adopted it, and 4427 keeps serving without a recompile storm.
3. Stop the job from the Shell Jobs page: within a probe round the loop starts a new one.
4. `ELING_DASHBOARD_SPAWNER=backend`: no job row, `[pnpm-dev]` lines back in the backend log, old behaviour.

---

## 5. Rollback

Set `ELING_DASHBOARD_SPAWNER=backend` and restart the backend. The legacy home runs the exact pre-change code path; the `Tag` field is ignored by the legacy path and tolerated by old readers, so no registry migration is needed. A `dashboard-dev` job still running from the shell-job path is left alone (the port probe keeps it healthy); stop it from the Shell Jobs page if you want it gone, and note that the "no job row" manual check only holds once it is stopped.

---

## 6. Known limitations

- **Job-object inheritance.** DevRelay assigns the backend to a `KILL_ON_JOB_CLOSE` job, so a shell job started by the backend inherits it and dies when the relay itself exits. Backend *restarts* no longer kill it: `RestartChildAsync` now kills only the backend process (not its tree) and waits for 4417, not 4427, so the dashboard job keeps serving across a restart. Escaping the parent job entirely needs `BREAKAWAY_OK` plus a `CREATE_BREAKAWAY_FROM_JOB` launch (P/Invoke), a separate follow-up for relay exit.
- **Internal start bypasses `ShellGuard`**; a manual restart from the page enforces it, so a restart can be refused while the loop would still start the job.
- **The job is user-scope global.** Other workspaces see it in Shell Jobs; adoption filters by tag and repo root so supervision stays per-workspace.

---

## 7. Verification record (2026-12-12)

- `FrontendReconcileTests` including the new `ResolveSpawner_Matrix`: PASS.
- `ShellJobFrontendProcessHomeTests` (new, 6 tests): PASS.
- Combined frontend + convention + bootstrap filter (78 tests): PASS.
- Two deviations from the plan, both ruled in the execution ledger:
  - `FrontendSpawner` lives in its own file `Bootstrap/FrontendSpawner.cs`: `CodeOrganizationConventionTests.MultiTypeFiles_AreOnlySmallDtoGroups` rejects a second type in a 100+ line file.
  - Commits are deferred: the pre-commit API suite fails on `SkillApiTests.Store_repository_routes_crud_round_trip` (Windows temp-directory cleanup), unrelated to this change and reproducible without it. No hook bypass.
- Live check 2026-12-13: the shell-job home IS running in the dev stack (the registry shows `dashboard-dev` jobs), and the user confirmed the dashboard still dies when the backend goes down - each job reconciles to `Lost` with no exit code. That is the DevRelay job-object limitation of §6, now reproduced; escaping the parent job is the remaining follow-up.
- Live check 2026-12-14: after the DevRelay restart change, the dashboard job `65cc22f3` stayed `Running` from 15:42 while the backend was restarted repeatedly (backend generations at 16:07, 16:12, 16:37, 16:54), so backend-restart survival is verified for the first time. `[prewarm] /dashboard answered 200` in the backend log at 16:42 proves the new loop code is live. The hard-restart and untracked-owner takeover rules have NOT been observed firing yet - they are written and tested in isolation, not proven in the wild. The 500 wedge did recur twice and was recovered manually before these rules were live.

---

## 8. What shell jobs must provide for an independent dashboard

Recorded 2026-12-13 after the live check above. For the dashboard dev server to outlive the backend, the shell job subsystem needs:

1. **Job-object escape on Windows** (the only missing capability). The launcher creates the job process with `CREATE_BREAKAWAY_FROM_JOB`, and every ancestor job that must not reap it - DevRelay's `KillOnCloseJob` - is created with `JOB_OBJECT_LIMIT_BREAKAWAY_OK`. Without both flags, `KILL_ON_JOB_CLOSE` and `Process.Kill(entireProcessTree: true)` still take the job down. `ProcessStartInfo` cannot express the creation flag, so this needs a P/Invoke `CreateProcess` path.
2. **Stable identity.** `ShellJobRecord.Tag` (`dashboard-dev`), matched together with the repo root on adoption. Already present.
3. **Surviving registry.** File-backed store with pid + start-ticks reconciliation and reclaim on every read. Already present.
4. **Per-job environment.** `<id>.env.json` sidecar, reapplied on restart. Already present.
5. **Observability and control.** Log file, SSE tail, stop/restart/forget. Already present.
6. **Health policy stays outside.** Shell jobs deliberately do not auto-restart; the dashboard reconcile loop owns port probing, startup grace and backoff.

The start stays in-process (no HTTP create route): the dashboard job is started by the backend loop, never by a browser.
- Final review (2026-12-12): one Important finding fixed - a fresh spawn now resets `RespondedSinceSpawn` so the grace window applies again; four minors deferred (pending-row adoption race, flag-back guard, deeper home tests, live verification).
- Two-axis code review (Standards + Spec, 2026-12-12) fixes applied: adopted job id logged, gone-pid stop test, environment asserted against the child log, `services` made required, legacy `Stop` keeps its identity when the kill fails, duplicate `Stop` removed. Left as judgement calls: the `FrontendSpawner` name, `ResolveSpawner` living in `FrontendReconcile`, and a store-level `MarkStopped`.
