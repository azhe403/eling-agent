# RCA: Promotion Port Timeout / Host Crash Storm

**Period:** 2026-11-21 → 2026-12-03 (ongoing)
**Severity:** High — backend startup failures across workspaces, `tools/call` stalls
**Status:** Monitoring — no record after 12:03 UTC+7 on 2026-12-01; the ownership-lease implementation is running in Production but its source is not committed
**Scope:** Shared production backend log. Several client workspaces affected; their identifiers are omitted and only process IDs retained.

**Identifier policy:** client workspace names, internal hosts and local paths are redacted. Evidence uses process IDs, port numbers and method names only.

---

## Summary

Two ERROR templates from `Eling.Backend.HttpLoop` recur together:

- `Peer promotion timeout on port {Port} after {ElapsedMs}ms ({Ticks} polls, max wait {MaxWaitMs}ms, max polls {MaxPolls}); giving up`
- `HTTP host crashed on attempt #{Attempt}; retrying after jitter`, with `System.TimeoutException: Peer promotion timed out on port 4317 after ~75,000ms (5 polls). Max wait: 60000ms, Max polls: 20.`

Each failed attempt produces **two distinct records**, one from the wait side and one from the crash side. The two counts must not be merged into one.

| Log day | Timeout | Crash | Total | Snapshot time |
|---------|---------|-------|-------|---------------|
| 2026-11-25, morning | 94 | 92 | 186 | 09:01 UTC+7 |
| 2026-11-25, afternoon | 779 | 763 | 1,542 | 17:02 UTC+7 |
| 2026-11-26, morning | 171 | 171 | 342 | 09:01 UTC+7 |
| 2026-11-26, recheck | 238 | 237 | 475 | 10:15 UTC+7 |
| 2026-11-26, recheck 2 | 414 | 409 | 823 | 17:07 UTC+7 |
| 2026-11-27, recheck | 516 | 510 | 1,026 | 17:03 UTC+7 |
| 2026-11-29, recheck | 130 | 130 | 260 | 17:44 UTC+7 |
| 2026-11-30, 09:07 | 3 | 4 | 7 | 09:07 UTC+7 |
| 2026-11-30, full day | 601 | 595 | 1,196 | 17:04 UTC+7 |
| 2026-12-01, active file | 122 | 122 | 244 | 08:52 UTC+7 |
| 2026-12-01, re-read | 258 | 255 | 513 | 17:19 UTC+7 |
| 2026-12-01, full day (archived file) | 258 | 255 | 513 | 24:00 UTC+7 |
| 2026-12-02, full day (archived file) | 0 | 0 | 0 | 24:00 UTC+7 |
| 2026-12-03, active file | 0 | 0 | 0 | — |

On 2026-12-02 the full-day archived log has nothing in this family, and 2026-12-03 is clean so far. The one-off startup fault on 2026-12-03 belongs to the host lifecycle, not to port promotion: `Hosting failed to start` with `TaskCanceledException` in `KestrelServerImpl.BindAsync` at 05:21 in the development backend, followed by a normal start at 05:21:58. That startup cancellation is tracked in `2026-11-29-dashboard-lease-expired-heartbeat.md`. The lease-based waiting on a shared production port (`Still waiting for the dashboard owner lease...`, `expired heartbeat...`) is tracked in `2026-11-29-dashboard-lease-expired-heartbeat.md`, not here.

On 2026-12-01 the retries also ended in process death: 3 `Fatal` records (`BackgroundServiceExceptionBehavior ... StopHost`) with the same `TimeoutException`, two at 09:52 and one at 12:03 after attempt #19. The 12:03 case also logged `HttpLoopService failed` and `BackgroundService failed` at ERROR. A process that reaches this point stops completely, so its MCP session is lost too.

The last record of this family is at 12:03:39. A newer Production owner started at 14:47 and uses the lease path. This is consistent with old processes being replaced; it does not prove the storm cannot return, because a still-running old build would behave the same way. Lease-side problems are tracked in `2026-11-29-dashboard-lease-expired-heartbeat.md`.

## Timeline (recent)

| Time (UTC+7) | Event |
|--------------|-------|
| 2026-11-24 | Port changed from 4317 to 4417; storm followed the new port |
| 2026-11-25 13:12 | ZombieRecovery terminated a process holding the port |
| 2026-11-25 17:02 | Storm peaked at 1,542 records |
| 2026-11-26 17:07 | 823 records |
| 2026-11-27 08:57 | ZombieRecovery reclaimed the port from a zombie process |
| 2026-11-27 17:03 | 1,026 records; pid 33116 retrying (a client workspace) |
| 2026-11-29 11:30 | 260 records; pid 22676 at attempt #46 (a client workspace) |
| 2026-11-30 09:07 | 7 records; pid 24636 at attempt #2 (a client workspace) |
| 2026-11-30 17:04 | Full-day total 1,196; pid 7716 at attempt #9 (a client workspace) |
| 2026-12-01 08:52 | 244 records in the active file; three distinct client processes at attempts #2–#10, all timing out after ~75 s on the same port |

`Peer still waiting on port 4317` has **0 records** on 2026-11-25, 11-26, 11-27, 11-29 and 11-30, so the waiting side stopped logging while the timeout/crash side continued.

## Root cause

A fixed promotion port is contended by several backend processes launched concurrently on the same machine. `PortMonitor.WaitForPortFreeAsync` gives up after ~75 s (5 polls) even though its configured limits are `MaxWaitMs = 60000` / `MaxPolls = 20`; `HttpLoop.RunAsync` then retries with jitter and logs an ERROR.

Moving the port from 4317 to 4417 on 2026-11-24 did not help, because the contention follows whichever port is configured. This is a shared-machine process-coordination problem, not a defect unique to one workspace. Zombie processes held the port on 2026-11-25 and 2026-11-27.

A dedicated ownership-lease design (`docs/superpowers/specs/2026-11-26-dashboard-owner-lease-design.md`) was approved and implemented in the working tree across 2026-11-28/29. The running backend already emits the new lease's WARN signatures, but the old port-error path still appears, so this RCA stays open until the lease path is committed and deployed.

## Evidence

- `backend.jsonl`, literal `contains` counts per table above; `filteredTotal` from the Eling log tool.
- Stack frames: `PortMonitor.WaitForPortFreeAsync` → `HttpLoop.RunAsync` → `HttpLoopService.ExecuteAsync`. Local paths in raw records are omitted.
- Process IDs observed recently: 18008, 45396, 36436, 32148, 33116. `ProjectId` was checked on every record before grouping; client identities are omitted.
- `AspNetEnvironment: Production`, `CorrelationId: -` throughout. Counters are volatile and were re-read at each snapshot.

## Impact

- Affected workspaces have no backend while promotion fails; MCP `tools/call` stays queued.
- This remains one of the two dominant signatures in the shared log.

## Resolution

**Short-term (code):**
```csharp
const int MaxWaitMs = 60_000;
const int MaxPolls = 20;
if (elapsedMs > MaxWaitMs || polls > MaxPolls) {
    logger.LogError("Peer promotion timeout on port {Port} after {ElapsedMs}ms", port, elapsedMs);
    break; // stop the endless retry loop
}
```

**Long-term:** the ownership-lease design above replaces port polling with an atomic lease, releasing it on every owner exit. No implementation until the design is approved.

## Prevention

- Circuit breaker on the promotion wait; rate-limit repeated identical timeout logs.
- Integration test: concurrent backend startup for several workspaces plus forced promotion timeout.

## Related Issues

- Zombie backend recovery on 2026-11-24/25/27 — a process held the port after startup.
- 2026-11-22 scoped `DocsService` startup crash — a different cause of failed binding, already fixed.
