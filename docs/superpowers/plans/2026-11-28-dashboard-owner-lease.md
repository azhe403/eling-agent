# Dashboard Owner Lease Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace port-listener polling with an atomic, cross-process ownership lease so concurrent backend startups cannot produce `Peer promotion timeout` / `HTTP host crashed` storms.

**Architecture:** A dedicated JSON lease file under the machine-global agent directory, guarded by a named mutex, is the sole authority for which process owns the dashboard port. `HttpLoop.RunAsync` acquires first, starts a heartbeat before any slow startup work, binds Kestrel as owner, and releases the lease in a `finally` covering every exit. Peers wait on the lease file with a cancellable poll and never probe the port.

**Tech Stack:** .NET 10, ASP.NET Core 10, C# 13, xUnit per-csproj, `System.Text.Json`, named `Mutex`, injectable `TimeProvider`.

**Spec:** `docs/superpowers/specs/2026-11-26-dashboard-owner-lease-design.md`

## Global Constraints

- All code, comments, tests, commits and docs in **English**.
- Do not modify `Eling.Core.CommitLease`, `Eling.Backend/Mcp/Tools/Commit*`, or `commit-leases.json`. The commit-lease store is git-only.
- Fixed port stays: `DashboardPort.Resolve()` (`ELING_DASHBOARD_PORT`, default 4317). No dynamic port allocation.
- Lease file path: `Path.Combine(CentralAgentDirectory.Resolve(), "dashboard-owner-lease.json")`. Machine-global, never committed.
- Mutex name: `Global\eling-dashboard-owner-leases`. Handle `AbandonedMutexException` as "gate acquired".
- Atomic write: write `<path>.tmp`, then `File.Move(tmp, path, overwrite: true)` under the mutex.
- Defaults: TTL 30 000 ms, heartbeat 5 000 ms, peer poll 2 000 ms. Env vars: `ELING_DASHBOARD_LEASE_TTL_MS`, `ELING_DASHBOARD_HEARTBEAT_MS`, `ELING_DASHBOARD_LEASE_POLL_MS`.
- `TryAcquireAsync` returns `null` on conflict; a competitor's record is never returned as acquired.
- Lease release happens in a `finally` covering every owner exit, before any wait or retry.
- `BuildWebApplication` gets explicit `ownerMode: true`; ownership is never inferred from `IsLoopbackListening`.
- Heartbeat starts immediately after acquisition, before `BuildWebApplication` and `IAuditIndex.RebuildAsync`. A `false` from `HeartbeatAsync` stops owner mode.
- Start ticks compare against the recorded owner's **current** `Process.GetProcessById(pid).StartTime`, never the caller's. Unknown ticks never trigger immediate release.
- After hard grace (`4 * TtlSeconds`), release and re-enter the normal atomic acquire loop, not a Kestrel bind race.
- **No commits without an explicit user request.** Do not run `git add` or any git-index command unless the user asks for a commit; the checkout is shared with other sessions.
- Touch only files listed in the tasks. Never modify or stage another session's WIP.
- Run tests per-csproj, never solution-wide chained commands.

## Review Focus

- Two processes call `TryAcquireAsync` at the same instant: exactly one gets a lease, the other gets `null` and keeps its own state unchanged. Pinned in Task 1.
- A process dies after acquiring but before `BuildWebApplication` finishes (slow audit rebuild): heartbeat already running, so the lease stays live. Pinned in Task 3.
- A PID is reused by an unrelated process: recorded ticks mismatch releases the lease; the mismatch is measured against the recorded owner's live start time. Pinned in Task 1.
- The fixed port is held by a non-Eling process: the lease holder's bind fails, `finally` releases the lease, and it falls back to peer wait without logging a storm. Pinned in Task 3.
- The lease file is corrupt or the mutex was abandoned by a dead holder: read errors are logged and treated as empty under the mutex; `AbandonedMutexException` still grants the gate. Pinned in Task 1.

---

### Task 1: DashboardOwnerLease record and store

**Files:**
- Create: `src/backend/Eling.Backend/Bootstrap/DashboardOwnerLeaseRecord.cs`
- Create: `src/backend/Eling.Backend/Bootstrap/DashboardOwnerLeaseStore.cs`
- Test: `tests/Eling.Backend.Tests/DashboardOwnerLeaseTests.cs`

**Interfaces:**
- Consumes: `CentralAgentDirectory.Resolve()`, `JsonDefaults.Shared`, `TimeProvider`.
- Produces:
  - `public sealed record DashboardOwnerLease(string LeaseId, int Port, int ProcessId, long ProcessStartTicks, DateTimeOffset Since, DateTimeOffset LastHeartbeat, int TtlSeconds)`
  - `public sealed class DashboardOwnerLeaseStore` with constructor `(string filePath, TimeProvider? timeProvider = null, ILogger<DashboardOwnerLeaseStore>? logger = null)` and methods:
    - `Task<DashboardOwnerLease?> TryAcquireAsync(int port, int pid, long startTicks, CancellationToken ct = default)`
    - `Task<DashboardOwnerLease?> ReadAsync(int port, CancellationToken ct = default)`
    - `Task<bool> HeartbeatAsync(string leaseId, int pid, long startTicks, CancellationToken ct = default)`
    - `Task<bool> ReleaseAsync(string leaseId, int pid, CancellationToken ct = default)`

- [ ] **Step 1: Write failing store tests**

```csharp
[Fact]
public async Task TryAcquire_FirstWins_SecondGetsNull()
{
    var a = await store.TryAcquireAsync(4317, 111, 1000);
    var b = await store.TryAcquireAsync(4317, 222, 2000);
    Assert.NotNull(a);
    Assert.Null(b);
    Assert.Equal(a.LeaseId, (await store.ReadAsync(4317))!.LeaseId);
}

[Fact]
public async Task Heartbeat_OnlyExactHolder_Extends()
{
    var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
    Assert.False(await store.HeartbeatAsync(lease.LeaseId, 222, 2000));
    Assert.True(await store.HeartbeatAsync(lease.LeaseId, 111, 1000));
}

[Fact]
public async Task ExpiredLease_DeadPid_ReleasedOnNextAcquire()
{
    // fake clock: acquire at T0, advance T0 + 31s
    var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
    clock.Advance(TimeSpan.FromSeconds(31));
    var next = await store.TryAcquireAsync(4317, int.MaxValue, 2000);
    Assert.NotNull(next); // int.MaxValue cannot be a live OS PID
}

[Fact]
public async Task CorruptFile_IsTreatedAsEmpty()
{
    await File.WriteAllTextAsync(storePath, "{not json");
    Assert.Null(await store.ReadAsync(4317));
    Assert.NotNull(await store.TryAcquireAsync(4317, 111, 1000));
}
```

Add: a concurrent-call test with `Task.WhenAll` of two acquires asserting one non-null and one null; a hard-grace test where a live-looking lease with no heartbeat for 121 s is released and replaced; a test that `ReleaseAsync` with the wrong pid returns false.

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~DashboardOwnerLeaseTests"`
Expected: FAIL, store type not found.

- [ ] **Step 3: Implement the store**

One record per `Port` in the file; all reads and writes under the named mutex with `5 s` gate timeout. Generate `LeaseId` with `Ulid.NewUlid().ToString()`. On acquire: sweep stale, return null if a live record for the port exists, else append and atomically save. On heartbeat/release: match `LeaseId`, `pid` and (for heartbeat) `startTicks`. Treat a corrupt or unreadable file as empty and log at DEBUG. No background sweeper.

- [ ] **Step 4: Run to verify green**

Run: same filter as Step 2.
Expected: PASS.

- [ ] **Step 5: Commit only if the user asks**

Report files changed and `git status --short`. Do not stage.

---

### Task 2: Config resolvers and current start ticks

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardPort.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/ProcessStartTime.cs`
- Test: `tests/Eling.Backend.Tests/DashboardLeaseConfigTests.cs`

**Interfaces:**
- Consumes: existing `DashboardPort.Resolve()` env-parse pattern; `Process.GetCurrentProcess().StartTime`.
- Produces:
  - `public static TimeSpan DashboardPort.ResolveLeaseTtl()` — `ELING_DASHBOARD_LEASE_TTL_MS`, default `TimeSpan.FromMilliseconds(30000)`.
  - `public static TimeSpan DashboardPort.ResolveLeaseHeartbeat()` — `ELING_DASHBOARD_HEARTBEAT_MS`, default `TimeSpan.FromMilliseconds(5000)`.
  - `public static TimeSpan DashboardPort.ResolveLeasePoll()` — `ELING_DASHBOARD_LEASE_POLL_MS`, default `TimeSpan.FromMilliseconds(2000)`.
  - `public static bool ProcessStartTime.TryGetUtcTicks(out long ticks)` — true with `Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks`; false with `ticks = 0` when the probe is denied.

- [ ] **Step 1: Write failing tests** for each resolver with env set to a positive integer, unset/blank/zero/negative falling back to the exact defaults, and `TryGetUtcTicks` being true in the test process.

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~DashboardLeaseConfigTests"`
Expected: FAIL, members not found.

- [ ] **Step 3: Implement** the three resolvers and `TryGetUtcTicks`, keeping `ProcessStartTime.Get()` unchanged for existing callers.

- [ ] **Step 4: Run to verify green**

Run: same filter. Expected: PASS.

- [ ] **Step 5: Commit only if the user asks.** Report files changed.

---

### Task 3: HttpLoop ownership flow

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/HttpLoop.cs` (both `RunAsync` and `BuildWebApplication`)
- Test: `tests/Eling.Backend.Tests/DashboardLifecycleTests.cs`

**Interfaces:**
- Consumes: `DashboardOwnerLeaseStore`, `DashboardPort.ResolveLeaseTtl/ResolveLeaseHeartbeat/ResolveLeasePoll`, `ProcessStartTime.TryGetUtcTicks`, `ZombieProcessCleaner.TryClearZombieOnPortAsync`.
- Produces:
  - `BuildWebApplication(..., bool ownerMode, ...)` — the owner decision comes from the caller, not `IsLoopbackListening`.
  - `HttpLoop.RunAsync` acquires the lease, starts the heartbeat task before building the app, and releases in `finally`.
  - `WaitForLeaseAsync(int port, TimeSpan poll, ILogger logger, CancellationToken ct)` — private helper in `HttpLoop`.

- [ ] **Step 1: Write failing integration tests**

```csharp
[Fact]
public async Task OwnerDies_PeerPromotes_WithoutPortPolling()
{
    // start two backends with a short lease TTL; kill the owner;
    // assert exactly one serves HTTP within TTL + poll + 10s margin
    // and the MCP stdio connection of the surviving peer stays open.
}

[Fact]
public async Task TenConcurrentStarts_ProduceNoPromotionTimeout()
{
    // start ten backends against one port; collect their log output;
    // Assert.DoesNotContain("Peer promotion timeout", logs);
    // Assert.Equal(1, dashboardOwnerCount);
}

[Fact]
public async Task GracefulShutdown_ReleasesLease()
{
    // start one backend, stop it cleanly, read the lease file:
    // Assert.Null(store.ReadAsync(port)) after shutdown.
}
```

Add a test that binds a foreign TCP listener on the dashboard port and asserts the lease holder releases and becomes a peer, with no `HTTP host crashed` ERROR.

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~DashboardLifecycleTests"`
Expected: FAIL on the new tests.

- [ ] **Step 3: Refactor `RunAsync`**

Loop: `TryAcquireAsync`; `null` → `WaitForLeaseAsync` then `continue`. On acquire, start a linked-CTS heartbeat task that calls `HeartbeatAsync` every `ResolveLeaseHeartbeat()` and stops owner mode if it returns false. Wrap `BuildWebApplication(..., ownerMode: true)` and `app.RunAsync(ct)` in `try/catch` (bind failure → zombie cleanup) / `finally` (cancel heartbeat, await it, `ReleaseAsync`, dispose app). After `finally`, call `WaitForLeaseAsync` and loop. `WaitForLeaseAsync` polls `ReadAsync(port)` at the configured interval, logs DEBUG, escalates to WARN after five minutes, and never probes the port or builds an app.

- [ ] **Step 4: Change `BuildWebApplication`** to accept explicit `ownerMode` and remove its `IsLoopbackListening` probe. Keep Kestrel bind, routes, self-registration, audit rebuild gating and dev frontend spawn driven by that flag.

- [ ] **Step 5: Run to verify green**

Run: same filter as Step 2. Expected: PASS, including the ten-backend no-storm test.

- [ ] **Step 6: Commit only if the user asks.** Report files changed.

---

### Task 4: Retire port polling and final verification

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/HttpLoop.cs` (remove remaining `PortMonitor` call sites)
- Keep: `src/backend/Eling.Backend/Bootstrap/PortMonitor.cs` (unused; deletion deferred to avoid touching unrelated tests)
- Test: `tests/Eling.Backend.Tests/DashboardLifecycleTests.cs`

**Interfaces:**
- Consumes: nothing new; verifies Task 3 removed all `PortMonitor.WaitForPortFreeAsync` calls from `HttpLoop`.

- [ ] **Step 1: Add a convention test** asserting `HttpLoop.cs` source text does not contain `WaitForPortFreeAsync`.

- [ ] **Step 2: Run to verify red** with the same lifecycle filter. Expected: FAIL before removal.

- [ ] **Step 3: Remove the remaining call sites** and confirm no other file in `src/backend` references `PortMonitor` via codebase search. Do not delete the file.

- [ ] **Step 4: Run the full backend test project**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj`
Expected: PASS.

- [ ] **Step 5: Commit only if the user asks.** Report `git status --short`.

---

## Self-review notes

- Spec §2 non-goals: no commit-lease changes (Tasks 1–4 touch only `Eling.Backend/Bootstrap` and backend tests); no dynamic port (resolvers keep `DashboardPort.Resolve()`); no HTTP surface; no supervisor.
- Spec §4.1 API contract: Task 1 pins `null` on conflict, `ReadAsync`, exact holder checks.
- Spec §4.2 liveness: Task 1 covers TTL, dead PID, live PID, unknown ticks and hard grace; Task 2 supplies `TryGetUtcTicks`; Task 3 starts the heartbeat before slow startup work.
- Spec §4.3 HttpLoop: Task 3 covers explicit `ownerMode`, bind failure, `finally` release and peer wait; Task 4 removes port polling.
- Spec §4.4 config: Task 2 pins all three env vars and defaults.
- Spec §5 tests: every listed case maps to Task 1, 2 or 3; the "zero promotion timeout" regression is in Task 3 Step 1.
- Review Focus: all five conditions have a named test in Task 1 or Task 3.
- No commit steps are executable without a separate user request, matching the repo's shared-checkout policy.
