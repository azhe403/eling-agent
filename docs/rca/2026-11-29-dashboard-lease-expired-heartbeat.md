# RCA: Dashboard Owner Lease Heartbeat Expired While Owner Alive

**Date:** 2026-11-29 → 2026-12-14 (quiet 12-09/12-10, then small recurring counts: 18 lease records on 12-13 including `was not renewed`, 6 on 12-14 including `expired heartbeat`)
**Severity:** Medium–High — a transient file error drops dashboard ownership; top WARN family on 2026-12-01
**Status:** Open; heartbeat failure cause identified on 2026-12-01, not fixed
**Scope:** This workspace (Development) and the shared Production log. Client-workspace identifiers are omitted.

> **2026-12-01 update:** the heartbeat-delay explanation under "Root cause" below is superseded for the 2026-12-01 occurrences. See "Findings 2026-12-01" at the end.

**Identifier policy:** local paths and client identifiers are redacted; evidence uses the lease ID, process ID, port and method names only.

---

## Summary

The newly running `DashboardOwnerLeaseStore` logged:

```
Dashboard owner lease {LeaseId} on port {Port} has an expired heartbeat but process {Pid} is still alive with matching start ticks; keeping it until hard grace.
```

`LeaseId = 01M8JS9PJVEW0TMD52KDSXEXJ7`, `Port = 4417`, `Pid = 23372`, `SourceContext = Eling.Backend.Bootstrap.DashboardOwnerLeaseStore`, `AspNetEnvironment = Development`.

This warning was added deliberately in the final fix wave: when the recorded owner is still alive with matching start ticks but its heartbeat has passed TTL, the store keeps the lease until hard grace (`4 * TtlSeconds`) instead of releasing it, preventing two owners.

On 2026-11-30 a second, related signature appeared from `HttpLoop`:

```
Dashboard owner lease {LeaseId} on port {Port} was not renewed; stopping owner mode
```

This is the other half of the same behavior at the caller level: when `HeartbeatAsync` returns false, `HttpLoop` cancels owner mode. One of those cancellations landed during Kestrel startup and produced `Hosting failed to start` with `System.Threading.Tasks.TaskCanceledException` in `KestrelServerImpl.BindAsync`. Both signatures are grouped here because they share one root cause: a heartbeat that did not renew in time.

## Evidence

- `backend.jsonl`, literal `contains = "expired heartbeat"` → `filteredTotal = 1` at 17:44 UTC+7 on 2026-11-29.
- The record carries a valid ULID lease, a live PID and matching start ticks, so this is not a stale or corrupted lease.
- No `Peer promotion timeout` or `HTTP host crashed` line is correlated with this lease ID in the same window, so no promotion failure was observed.
- On 2026-11-30: `contains = "was not renewed"` → `filteredTotal = 3` (all `SourceContext: Eling.Backend.HttpLoop`, port 4417, `ProjectId` = this workspace, Development); lease IDs include `01M8MR68FQCA8B4V9BXGP52EPC` and `01M8MSP6X7E61YSM3PC93558G4`.
- `contains = "Hosting failed to start"` → `filteredTotal = 1` at 08:04 UTC+7 (same pid 23576, `EventId = HostedServiceStartupFaulted`, `TaskCanceledException` in `KestrelServerImpl.BindAsync`) at the 09:07 snapshot; full-day 2026-11-30 count is **2**, the second at 11:32 logged at WARN with no exception detail.
- Full-day 2026-11-30 `was not renewed` count remains **3**, so the heartbeat loss did not recur later in the day.

## Root cause

The owner's heartbeat task failed to renew the lease within TTL (30 s) while the process remained alive. Plausible contributors, in order:

1. The store's async methods block up to 5 s on `Mutex.WaitOne` under cross-process contention (deferred Task 1 minor), delaying the heartbeat loop.
2. A long GC pause or CPU starvation in the owner process postponed the timer callback.
3. Process suspension (desktop sleep / debugger pause) froze the loop while wall-clock time advanced.

The log does not distinguish these, so the cause is stated as a heartbeat delay, not a specific trigger. The store's behavior is correct: keeping the lease until hard grace is safer than releasing it to a second owner.

## Impact

- On 2026-11-29: one WARN; the lease stayed held up to 120 s past TTL, so peers could wait longer than necessary before promotion.
- On 2026-11-30: three `was not renewed` WARN records and one `Hosting failed to start` ERROR. When the cancellation lands during Kestrel startup, the owner serves no HTTP at all until the next acquire loop, so a brief dashboard outage is plausible. No double ownership was observed.

## Resolution

1. Ensure the heartbeat interval has generous margin under TTL, and verify the heartbeat task is not awaited behind slow startup or mutex work. If a heartbeat loss is detected during Kestrel startup, finish binding before stopping owner mode, or skip the startup work entirely when the lease is already gone, so `Hosting failed to start` is not logged as an ERROR for an expected cancellation.
2. Offload the blocking named-mutex gate to a thread-pool thread so a 5 s gate timeout cannot stall the heartbeat (deferred Task 1 minor).
3. Log the first expired-heartbeat event at DEBUG and promote to WARN only if it repeats, since the condition self-heals at hard grace.
4. Add a counter so repeated heartbeat stalls are visible in the dashboard instead of being inferred from logs.

## Fix applied (2026-11-30)

`HttpLoop.cs` now checks `ownerCts.Token.ThrowIfCancellationRequested()` before `app.RunAsync` instead of only the host `cancellationToken`. `ownerCts` is linked to the host token, so this covers shutdown and heartbeat loss without entering Kestrel bind with an already-cancelled token.

A regression test `HeartbeatLossDuringStartup_DoesNotFaultKestrelBind` revokes the lease during a deliberately slow audit rebuild and asserts no `Hosting failed to start` appears. Verification: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~DashboardLifecycleTests"` → 15/15 passing. Note: the new test was already green before the one-line change, so the exact production symptom was not reproduced in the harness; the change is a defensive correction consistent with the RCA, not a proven repro fix.

## Prevention

- Add a test that simulates a delayed heartbeat and asserts the lease survives until hard grace and is then re-acquired atomically.
- Monitor heartbeat interval drift rather than relying on this WARN.

## Related Issues

- Promotion port storm RCA (`2026-11-21-promotion-port-timeout.md`) — the old mechanism this lease replaces; still active on 2026-11-29.
- Dashboard owner lease design (`docs/superpowers/specs/2026-11-26-dashboard-owner-lease-design.md`) §4.2 liveness rules and §7 mutex-blocking risk.

---

## Findings 2026-12-01

### Counts (active log, about 17:19 UTC+7)

| Template | Level | Count |
|----------|-------|-------|
| `... has an expired heartbeat but process {Pid} is still alive ...` | WARN | 1,029 at 17:19; **365 final full-day** |
| `Still waiting for the dashboard owner lease on port {Port} ...` | WARN | 77 at 17:19; **161 final full-day** |
| `Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode` | WARN | 27 at 17:19; **17 final full-day** |
| `Failed to acquire the dashboard owner lease on port {Port}; retrying` | ERROR | 1 (`UnauthorizedAccessException` from `File.Move` in `SaveCore`) |

**Correction (2026-12-02, full-day re-read of the archived `backend-2026-12-01` file):** the 17:19 snapshot numbers above were inflated by concatenated log lines; the tool's `filteredTotal` counts matches per line, and lines containing two glued records are counted as both. Final full-day counts: expired heartbeat **365**, still waiting **161**, heartbeat failed **17**. Breakdown of the 17 heartbeat failures: **11 `UnauthorizedAccessException`** from `File.Move(..., overwrite: true)` in `DashboardOwnerLeaseStore.SaveCore`, and **6 `TimeoutException: Timed out after 00:00:05 waiting for the dashboard owner lease gate`** from `DashboardOwnerLeaseStore.EnterGate`.

### 2026-12-02

Counts are from the active log with literal template filters; the active log contains some glued lines, so treat them as approximate. No ERROR-level records.

| Template | Level | Count |
|----------|-------|-------|
| `... has an expired heartbeat but process {Pid} is still alive ...` | WARN | 366 |
| `Still waiting for the dashboard owner lease on port {Port} ...` | WARN | 142 |
| `Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode` | WARN | 7 (**all `TimeoutException` on the 5 s gate; 0 `UnauthorizedAccessException`**) |

The 2026-12-02 variant is `System.TimeoutException: Timed out after 00:00:05 waiting for the dashboard owner lease gate.` at `DashboardOwnerLeaseStore.EnterGate` (`DashboardOwnerLeaseStore.cs:247`) from `HeartbeatAsync` → `WithGate`. So on 2026-12-01 the transient cause was file access on `File.Move`, on 2026-12-02 it is mutex-gate contention; both then trigger the same `catch (Exception)` in `HttpLoop.RunHeartbeatAsync`, and both are magnified by a busy shared production port where several backend processes across several workspaces contend for one machine-global lease mutex and one lease file. The same window also shows `Docs watcher error`, `Docs rescan failed`, `Audit flush failed` (`SQLite Error 5: database is locked`) and `Database unavailable` — a machine-wide event storm rather than one faulty process. No `UnauthorizedAccessException` on 2026-12-02.

### 2026-12-03

| Template | Level | Count |
|----------|-------|-------|
| `... has an expired heartbeat but process {Pid} is still alive ...` | WARN | 110 |
| `Still waiting for the dashboard owner lease on port {Port} ...` | WARN | 211 |
| `Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode` | WARN | 5 (all `TimeoutException` on the 5 s gate; 0 `UnauthorizedAccessException`) |
| `Failed to acquire the dashboard owner lease on port {Port}; retrying` | ERROR | 0 |

**New variant — a dead owner lease nobody reclaims, and it is on the development port.** Lease `01M8X7VD3WGQJHDAR9JKS2C0BW` on **port 4417** records owner pid 49860. From 13:01:40 every poll logs `expired heartbeat but process ... is still alive with matching start ticks; keeping it until hard grace` — 37 records for that one lease id. Yet the same pid 49860 is still writing normal activity afterwards (e.g. an identity 500 record at 13:19:58), and there is **no** `heartbeat failed`, **no** `heartbeat stopped`, and **no** `released` record for that lease.

What the code explains:

1. `IsRevocable` (`DashboardOwnerLeaseStore.cs:177-201`) returns `false` for an expired lease whose process still matches start ticks, so `SweepStaleLocked` keeps it until hard grace, and it logs the WARN **inside** `IsRevocable`, i.e. on every `ReadAsync` poll by every waiting peer. That is the repetition mechanism.
2. `HeartbeatAsync` returns `false` only when `IsRevocable` is true; it does not check its own TTL, so a heartbeat is still accepted after the TTL has passed. If the owner's heartbeat loop were alive, the lease would renew and the WARN would stop.
3. There is no heartbeat record for this lease in the log at all (the `renewed` / `stopped` messages are Debug and Debug records are present in this file), which points to the owner's heartbeat loop not running — it was never started for this owner, or it exited without logging. Which of the two is **not proven**; a debug-log gap cannot be ruled out.
4. Hard grace is 4 × TTL (default 30 s → 120 s). If the WARN stopped at 13:01:44 only because hard grace passed, the lease would then be swept; that is consistent with the 37-record burst, but the sweep is logged only at Debug and none was found.

So the defect this day is different from 2026-12-01/02: not a lost owner, but an **expired owner lease that keeps a live process from owning 4417 while the process itself appears healthy**. The observable effect is that the port is not served by the process that thinks it holds it, until hard grace expires.

Likely cause to verify next: an owner path that acquires the lease but does not start `RunHeartbeatAsync` (or starts it with a token already cancelled) — for example a code path added after the heartbeat was introduced. A test that acquires a lease, does not start the heartbeat, and asserts a waiting peer reclaims the port within TTL + one poll would pin this down.

**Related startup fault (2026-12-03, 05:21).** `Hosting failed to start` at ERROR with `System.Threading.Tasks.TaskCanceledException` in `KestrelServerImpl.BindAsync` → `KestrelServerImpl.StartAsync` → `GenericWebHostService.StartAsync`, from the development backend, followed by a normal start at 05:21:58. A bind cancelled during host startup is the startup-side twin of a heartbeat that stops: both leave an owner that no longer serves. The same process also logged `Codebase watcher failed to start on {Root}.` at ERROR at 05:31 with `TaskCanceledException` from `SqliteCodebaseIndex.OpenAsync` → `GetStatsAsync` → `CodebaseWatcherService.LogIndexStateAtStartupAsync`. That helper's contract says it "never throws", but it catches `Exception` **except** `OperationCanceledException` (`CodebaseWatcherService.cs:143`), so a cancellation escapes it, skips the consent check, and lands in the start-up `catch` that logs ERROR. If the stopping token is cancelled, this ERROR is expected noise; the defect is that the contract and the filter disagree.

The expired-heartbeat records cover both the production port and the development port. The Production backend is running the lease implementation although the lease source files are still untracked in git.

### Verified timeline (production port, lease `01M8RECNX5Q5HAC3ENGGRPPY6V`, owner pid 43688)

| Time (UTC+7) | Event |
|--------------|-------|
| 16:22:19 | Last successful renewal |
| 16:22:24 | Heartbeat throws `UnauthorizedAccessException`; owner mode is stopped |
| 16:22:49 | TTL (30 s) has passed; waiting peers start logging "expired heartbeat" about every 2 s |
| 16:22:54 | The owner releases the lease (`Released: true`), about 30 s after the failure |

### Root cause

1. `HttpLoop.RunHeartbeatAsync` treats **any** exception as lease loss: it cancels owner mode on the first failure, although 25 s of TTL remain. This is confirmed from the code and the timeline.
2. The heartbeat stops immediately, but the release happens only after the host has finished shutting down. In the traced case this took about 30 s, which is longer than the remaining TTL. That the delay is the host shutdown waiting on open connections is a likely explanation, not verified.
3. The expired-heartbeat WARN is written inside `IsRevocable`, which runs on every `ReadAsync` poll by every waiting peer. One stalled lease therefore produces many identical WARN records.
4. Why Windows denies access is **not proven**. The acquire error shows `File.Move(..., overwrite: true)` failing. A short-lived handle on the destination file held by another process is the leading hypothesis. The heartbeat stack trace has no line numbers, so its failing call is not pinned down.

"Still waiting" is the normal state of a follower process and does not indicate a fault by itself.

### Recommended fix

1. Retry the lease file replace (and read) a few times with short backoff.
2. In the heartbeat loop, tolerate transient I/O and access errors while the lease is still inside its TTL; stop owner mode only when renewal returns `false` or the TTL budget is nearly used up.
3. Keep renewing, or release first, while the owner host drains.
4. Log the expired-heartbeat condition once per lease at WARN and lower "Still waiting" to Information.
5. Test: inject one `UnauthorizedAccessException` into the heartbeat and assert the owner keeps the lease.

No code was changed during this triage.

## Fix applied (2026-12-03)

Test-first, in `DashboardOwnerLeaseStore` plus its tests:

1. **Bounded file retry.** `LoadCore`/`SaveCore` now go through `ReadWithRetry` and a retrying write path: 3 attempts, 15 ms apart, for `IOException` and `UnauthorizedAccessException`. `FileNotFoundException` / `DirectoryNotFoundException` are still treated as "no lease" without retrying. A persistent failure still propagates, so a peer keeps waiting instead of assuming a free port.
2. **A late heartbeat inside hard grace renews again.** `HeartbeatAsync` now refuses only `BeyondHardGrace` instead of `IsRevocable`. An owner that proves liveness after a missed TTL resumes normal operation rather than being held hostage until hard grace; a removed or replaced lease still returns `false` and stops owner mode.
3. **The expired-heartbeat warning is logged once per lease.** The message moved behind a per-lease id guard, and the id is cleared on renewal, release and sweep. This is the fix for the 1,029 / 365 / 110 repeats: the WARN sat inside `IsRevocable`, which runs on every peer poll.

Verification: `dotnet test --filter "FullyQualifiedName~DashboardLeaseConfigTests|FullyQualifiedName~DashboardOwnerLeaseTests"` → **47/47 passing**; the four new tests were red before the change. `DashboardLifecycleTests` (real spawned processes on the dashboard port) were **not** run: they are excluded from the pre-commit hook and would contend with the running backend.

## Findings 2026-12-07 / 2026-12-08

| Template | 12-07 full day | 12-08 to ~14:00 |
|----------|----------------|-----------------|
| `Still waiting for the dashboard owner lease on port {Port} ...` | **262** | **156** |
| `... has an expired heartbeat but process {Pid} is still alive ...` | 16 | 0 |
| `Dashboard owner heartbeat failed for lease {LeaseId}; stopping owner mode` | 9 (all `TimeoutException` on the 5 s gate) | 7 (all `TimeoutException` on the 5 s gate) |
| `Dashboard owner lease {LeaseId} on port {Port} was not renewed; stopping owner mode` | — | 1 |
| `Failed to acquire ...` (ERROR) | 0 | 0 |

With Redis and database cached-schema at **0** on both days, this is now the **largest WARN family**: ~287 of 458 WARN on 12-07 and ~157 of 233 on 12-08.

- The once-per-lease guard works: expired-heartbeat dropped from hundreds per day (12-01/02) to 16, and 0 on 12-08.
- "Still waiting" is the follower's normal state (one record per waiting process per interval, `Waited` 00:10:00 → 01:00:00 against a live owner on the production port). It is volume, not a fault. Recommended fix item 4 (lower it to Information, or log only on holder change) is the remaining lever and is **not done**.
- The 5 s gate-timeout variant of `heartbeat failed` still occurs (9 on 12-07), and each one stops owner mode: follow-up "tolerate transient errors in `RunHeartbeatAsync`" is still open.

## Fix applied (2026-12-08)

Test-first, in `HttpLoop` plus `DashboardOwnerLeaseTests`:

1. **"Still waiting" is Information, not WARN.** `WaitForLeaseAsync` now delegates to `WaitForLeaseCoreAsync(..., reportEvery, ...)` (default every 5 min, unchanged) and logs the reminder at Information. This removes the largest WARN family of 12-07/12-08 (262 / 156) without losing the record.
2. **A transient heartbeat failure inside the TTL keeps owner mode.** `RunHeartbeatAsync` catches a non-cancellation exception from `HeartbeatAsync` (gate timeout, file in use), logs it at Information, and retries on the next interval as long as *time since the last successful renewal + interval < TTL*. Only when that budget is spent does it log the existing WARN and cancel owner mode. `renewed == false` (lease gone or replaced) still stops owner mode at once.

Tests: `WaitForLease_LiveHolder_ReportsStillWaitingAtInformationNotWarning` and `Heartbeat_TransientFailureInsideTtl_KeepsOwnerMode` were red before the change (Warning level; owner mode cancelled) and are green after; `Heartbeat_FailureWithNoTtlBudgetLeft_StopsOwnerModeWithWarning` guards the stop path. `DashboardOwnerLeaseTests` + `DashboardLeaseConfigTests` **50/50**. Full `Eling.Backend.Tests` without `DashboardLifecycleTests`: **1619/1620**; the one failure is a `DocsDirWatcherTests` timing assertion that moves between tests across reruns (unrelated flake). `DashboardLifecycleTests` were not run (real processes on the dashboard port).

**2026-12-09 recheck:** `Still waiting` **0**, `heartbeat failed` **0**, `was not renewed` **0**, `expired heartbeat` **0** in the active log to ~16:20. All four lease WARN families vanished at once, which is consistent with the 12-08 change being deployed (or with no lease contention at all in that window). Since no gate-timeout WARN appears either, the transient-failure path cannot be evaluated from this day's log.

Still open: release still waits for the host to drain, and the 2026-12-03 dead-owner variant (a lease with no heartbeat loop at all) is not fixed by this. `RunHeartbeatAsync` still cancels owner mode on any non-cancellation exception, and the release still waits for the host to drain; both are tracked here as follow-ups.
