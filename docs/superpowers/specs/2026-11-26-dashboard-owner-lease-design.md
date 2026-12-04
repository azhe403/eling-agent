# Dashboard Owner Lease Design

> Status: Approved by the user on 2026-11-28. Next step: implementation plan.
> Problem: `docs/rca/2026-11-21-promotion-port-timeout.md` (823 ERROR on 2026-11-26).
> Prior art: `docs/superpowers/specs/2026-09-02-port-takeover-design.md` introduced the current port-polling takeover.

## 1. Purpose

Replace port-listener polling as the source of truth for "which backend owns the dashboard" with an explicit, cross-process **ownership lease**. The lease is the authority; the port is only a bind detail. A backend acquires the lease first, then binds Kestrel. Peers wait on the lease, not on the port, so concurrent starts cannot produce hundreds of `Peer promotion timeout` / `HTTP host crashed` records.

The MCP stdio host stays alive for every process throughout, unchanged.

## 2. Goals and non-goals

### 2.1 Goals

- Exactly one owner per machine + dashboard port at a time, decided atomically.
- A peer promotes when the owner releases the lease or the lease expires after owner death.
- No `Peer promotion timeout` ERROR from normal multi-backend contention.
- Preserve current owner behavior: REST/UI/SSE, self-registration, dev frontend spawn.
- Reuse established repo patterns for cross-process files, mutexes and PID liveness.

### 2.2 Non-goals

- No changes to `Eling.Core.CommitLease`, `commit-lease` MCP tools, or git workflows. That store is for git commit coordination only.
- No dynamic port allocation. The port remains `DashboardPort.Resolve()` (`ELING_DASHBOARD_PORT`, default 4317).
- No supervisor process, no change to dashboard routes, no frontend architecture change.
- No HTTP/API surface for the lease in this phase.

### 2.3 Anti-goals

- A live lease whose PID is dead must never block promotion.
- A foreign process merely listening on the port must never be mistaken for a live Eling owner.
- Waiting peers must not emit repeated WARN/ERROR lines, and `tools/call` must not queue indefinitely.

## 3. Approaches

| Approach | Tradeoff | Verdict |
|---|---|---|
| Reuse `JsonCommitLeaseStore` with a new `DashboardOwner` kind | Gets mutex/TTL/heartbeat for free, but couples dashboard startup to a git-commit store whose scope is checkout + branch; ownership here is machine + port. Also violates the stated boundary that the store is commit-only. | Rejected by user. |
| Dedicated JSON lease file + named mutex, separate from commit leases | Clean scope, no git coupling, reuses proven patterns (`CacheFileLock`, `JsonCommitLeaseStore`) without sharing state. Needs its own small store and tests. | **Chosen.** |
| Named mutex held for process lifetime, no file | Simplest, but carries no PID, port, heartbeat or start-tick metadata; an abandoned mutex tells us someone died but not who or whether the port is free. Harder to make promotion deterministic. | Rejected. |
| Dynamic port (port 0) + published endpoint | Eliminates fixed-port contention entirely, but changes URL construction, frontend spawn and every client that assumes 4317/4417. Much larger blast radius. | Deferred. |

## 4. Architecture

### 4.1 New component

`DashboardOwnerLeaseStore` under `src/backend/Eling.Backend/Bootstrap/`, with a small immutable record:

```
DashboardOwnerLease {
  LeaseId: string        // ULID, issued at acquire
  Port: int
  ProcessId: int
  ProcessStartTicks: long  // guards against PID reuse
  Since: DateTimeOffset
  LastHeartbeat: DateTimeOffset
  TtlSeconds: int
}
```

Storage: `{globalAgentDir}/dashboard-owner-lease.json`, machine-global, never committed. One active record per `Port`. Cross-process gate: named mutex `Global\eling-dashboard-owner-leases`, with `AbandonedMutexException` handled as "we now own the gate" (same pattern as `CacheFileLock`). Writes are atomic via `.tmp` + `File.Move(overwrite: true)`. Unreadable JSON is logged and treated as empty; the mutex still prevents two writers.

Operations:

- `TryAcquireAsync(port, pid, startTicks, ct) -> DashboardOwnerLease?` — under the gate, sweep stale, then **return null on conflict** (do not return the competitor's record). On success, store and return the newly issued lease. This keeps the `HttpLoop` branch unambiguous: `null` means wait, non-null with our own `LeaseId`/PID means owner.
- `ReadAsync(port, ct) -> DashboardOwnerLease?` — read-only view for diagnostics and waiting peers.
- `HeartbeatAsync(leaseId, pid, startTicks, ct) -> bool` — extends `LastHeartbeat` only for the exact holder.
- `ReleaseAsync(leaseId, pid, ct) -> bool` — removes only that lease, only by its holder.

`TimeProvider` is injected; tests use a fake.

### 4.2 Liveness rules

- Owner heartbeats every 5 seconds; default TTL 30 seconds. Heartbeat starts **immediately after lease acquisition**, before `BuildWebApplication` and before `IAuditIndex.RebuildAsync`, so a slow rebuild cannot let the lease expire unattended.
- A lease is **expired** when `now - LastHeartbeat > TtlSeconds`.
- If the owner process is gone (`Process.GetProcessById(pid)` throws) or its **current** start ticks differ from the recorded `ProcessStartTicks`, release the lease. The second operand is always the recorded owner's live start time, never the caller's. If `ProcessStartTime.Get()` had to fall back to `DateTimeOffset.Now` when the probe was denied, treat start ticks as unknown and keep the lease until TTL/hard grace rather than releasing it on that basis alone.
- PID alive with matching ticks but expired heartbeat: log a warning, keep the lease.
- Hard grace: if there has been no heartbeat for `4 * TtlSeconds` (120 s), release the lease and **re-enter the normal `TryAcquireAsync` loop**. Ownership is still decided atomically by the store; the Kestrel bind race is only a defensive backstop, never the primary decision mechanism.

### 4.3 HttpLoop changes

```
RunAsync:
  while (!cancelled):
    lease = await leases.TryAcquireAsync(port, pid, startTicks)
    if lease is null:
      await WaitForLeaseAsync(port, ct)   // cancellable, DEBUG log, WARN after minutes
      continue

    // owner: start heartbeat before any slow startup work
    heartbeatCts = linked(ct)
    heartbeatTask = StartHeartbeat(lease, heartbeatCts)
    try:
      app = BuildWebApplication(..., ownerMode: true)   // explicit, no port probe
      await app.RunAsync(ct)
      return 0 if cancelled
    catch (AddressAlreadyInUse / IOException bind failure):
      clearedZombie = await ZombieProcessCleaner.TryClearZombieOnPortAsync(...)
      // fall through to release, then wait as a peer
    finally:
      cancel heartbeat; await heartbeatTask
      await leases.ReleaseAsync(lease.LeaseId, pid, ct)   // every owner exit
      dispose app
    await WaitForLeaseAsync(port, ct)   // peer path after bind failure or unexpected stop
```

`BuildWebApplication` takes an explicit `ownerMode` argument instead of probing `IsLoopbackListening`. A lease holder always configures Kestrel to bind, routes, self-registration and (in dev) frontend spawn. If the port is genuinely occupied, bind fails, zombie cleanup runs, the lease is released in `finally`, and the process waits as a peer. Its gating of audit rebuild and update check follows the explicit `ownerMode` flag.

`WaitForLeaseAsync` polls the lease file at 2 seconds (configurable), is cancellable, logs at DEBUG, and escalates to WARN only after a few minutes. It never probes the port and never builds a `WebApplication`, so waiting costs one small file read per tick and no socket churn.

`PortMonitor.WaitForPortFreeAsync` is no longer used on the normal peer path. It is retained only if the bind-failure path still needs a port-free check; the builder decides and records that choice.

If `HeartbeatAsync` returns false, the lease has been lost (corrupt/lost record or mutex timeout). Log a warning, stop serving, best-effort release, and re-enter the acquire loop. Do not keep serving as an owner without a live lease.

### 4.4 Config

| Env var | Default | Purpose |
|---|---|---|
| `ELING_DASHBOARD_LEASE_TTL_MS` | 30000 | Lease TTL |
| `ELING_DASHBOARD_HEARTBEAT_MS` | 5000 | Owner heartbeat interval |
| `ELING_DASHBOARD_LEASE_POLL_MS` | 2000 | Peer lease poll interval |

All are resolved with the existing `DashboardPort.Resolve()` env-parse pattern.

## 5. Tests

- Store: first acquire wins under two concurrent callers and loser gets `null`; heartbeat only by exact holder (pid + start ticks); release only by holder; expired lease with dead PID released; expired lease with live PID kept with warning; expired lease with unknown start ticks kept until hard grace; hard-grace release followed by fresh acquire; abandoned mutex; corrupt JSON tolerated.
- HttpLoop integration: start two backends, kill the owner, confirm exactly one promotes within `TTL + poll + margin` and `tools/call` stays responsive; start ten backends concurrently and assert zero `Peer promotion timeout` ERROR records; graceful shutdown releases the lease; bind failure with a foreign listener releases the lease and falls back to peer wait; heartbeat starting before a deliberately slow audit rebuild prevents premature expiry; heartbeat loss stops owner mode.
- Regression: the 2026-11-26 port storm signature must not appear in the active log after the change.

Run per-csproj: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj`.

## 6. Files affected

- New: `src/backend/Eling.Backend/Bootstrap/DashboardOwnerLease.cs`, `DashboardOwnerLeaseRecord.cs`
- New: `tests/Eling.Backend.Tests/DashboardOwnerLeaseTests.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/HttpLoop.cs`, `DashboardPort.cs` (env resolvers)
- Modify: `src/backend/Eling.Backend/Bootstrap/McpHostArchitecture.cs` or whichever file owns `BuildWebApplication`, to add the explicit `ownerMode` parameter
- Modify: `tests/Eling.Backend.Tests/DashboardLifecycleTests.cs`
- Possibly remove/retire: `PortMonitor.cs` (builder decision per 4.3)

No changes to `Eling.Core.CommitLease` or `Mcp/Tools/Commit*`.

## 7. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Named mutex semantics differ on Linux | Verify on the CI platform; .NET named mutexes fall back to a file lock on Unix. |
| PID reuse makes a stale lease look live | Store `ProcessStartTicks`; require both pid and ticks to match. Unknown ticks never trigger immediate release. |
| Clock skew between processes | All timestamps use UTC `TimeProvider`; TTL is generous. |
| Corrupt lease file | Atomic `.tmp` write; read errors logged and treated as empty under the mutex. |
| Hung owner holds lease until hard grace | 120 s hard grace, then release and normal atomic acquire; one WARN, no ERROR storm. |
| Lease file left behind after crash | TTL + PID sweep; no background sweeper needed. |
| Slow startup outlives the first heartbeat | Heartbeat starts before `BuildWebApplication` and audit rebuild. |

## 8. Success criteria

1. `Peer promotion timeout` and `HTTP host crashed` from `HttpLoop` drop to zero under normal multi-backend contention.
2. Owner death still produces promotion within a bounded time and MCP stdio never drops.
3. Commit-lease behavior is unchanged; no commit tool or store file is touched.
4. All backend tests pass per-csproj.

## 9. Left to the builder

- Exact file path under the global agent directory (mirror `commit-leases.json` resolution).
- Whether to delete `PortMonitor.cs` entirely after the HttpLoop refactor.
- Whether to expose lease state to the dashboard later (out of scope here).
- Concrete env-var resolver helpers and their unit tests.

## 10. Decisions made during review

These were resolved by the designer, not left to the builder:

1. `TryAcquireAsync` returns `null` on conflict; the competitor's record is never returned as if acquired.
2. The lease is released in a `finally` covering **every** owner exit, before any wait or retry.
3. `BuildWebApplication` receives explicit `ownerMode: true`; ownership is not inferred from a port probe. Bind failure releases the lease and falls back to peer wait.
4. Start ticks are compared against the recorded owner's **current** `Process.GetProcessById(pid).StartTime`, never the caller's. Unknown ticks do not cause immediate release.
5. Heartbeat starts immediately after acquisition, before audit rebuild; a false heartbeat stops owner mode.
6. After hard grace, ownership is decided by a fresh atomic acquire, not by the Kestrel bind race.
