# Workspaces Port-Owner Badges Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Show every dashboard port a workspace's Eling instances hold (4317 and 4417 side by side) on the Workspaces page.

**Architecture:** The backend reads all leases from the machine-wide dashboard-owner lease file and attaches the ports each runtime PID holds to a new `ownedDashboardPorts` field of the runtime DTO; the dashboard aggregates them per workspace group and renders one badge per port. The existing perspective fields (`isDashboardOwner`, `dashboardPort`) keep their meaning, so the desktop app and every other consumer are unaffected.

**Tech Stack:** ASP.NET Core on .NET 10 (C#), Next.js 16 dashboard (React, TypeScript, Tailwind), xUnit, vitest.

**Spec:** docs/superpowers/specs/2026-12-11-workspaces-port-owner-badges-design.md

## Global Constraints

- Never run `pnpm build` / `next build` while the 4427 dev server runs; type-check with `pnpm --filter eling-dashboard exec tsc --noEmit` instead (repo AGENTS.md).
- Run backend builds/tests with a disposable output root (`$env:ELING_OUTPUT_ROOT='.bin-plan'`) so they never collide with the dev server's `.bin` (repo pre-push hook precedent). Never kill a user process to free a lock.
- `isDashboardOwner` / `dashboardPort` keep their current meaning; `ownedDashboardPorts` is additive.
- Lease acquire/heartbeat/release mechanics are untouched; the new read is read-only apart from the existing stale sweep that `ReadAsync` already performs.
- Commit protocol: take the Eling commit lease before the first `git add` and release it after the commit (or the failed attempt); never bypass hooks.

## Review Focus

1. Lease file missing, corrupt or unreadable → `/api/coordinator/runtimes` still answers 200 with today's fields; the page shows the old single badge or none, never an error. Pinned by Task 1's unreadable-lease test.
2. Remembered/offline rows (`processId` 0, `isAlive` false) → never get a port badge from a lease. Pinned by Task 2's aggregate test.
3. Several processes in one workspace → the union of ports, sorted and deduped, and a lease never leaks a port into another workspace. Pinned by Task 1's two-ports test and Task 2's dedupe test.
4. An older backend without `ownedDashboardPorts` → the frontend falls back to the serving owner's single port. Pinned by Task 2's fallback test.
5. A stale lease of a dead PID → swept, never marks the wrong process; PID reuse inside the TTL window is the accepted residual risk. Pinned by Task 1's stale-lease test.

---

### Task 1: Backend - every held dashboard port per runtime

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardOwnerLeaseStore.cs` (after `ReadAsync`)
- Modify: `src/backend/Eling.Backend/Dtos/RuntimeInfoDto.cs:12-74`
- Modify: `src/backend/Eling.Backend/Controllers/CoordinatorController.cs:40-129`
- Test: `tests/Eling.Backend.Tests/CoordinatorControllerTests.cs`

**Interfaces:**
- Consumes: `DashboardOwnerLeaseStore` and `DashboardOwnerLease(Port, ProcessId, ...)` as they exist today.
- Produces: `DashboardOwnerLeaseStore.ReadAllAsync(CancellationToken ct = default): Task<IReadOnlyList<DashboardOwnerLease>>`; `RuntimeInfoDto.OwnedDashboardPorts: IReadOnlyList<int>?` (JSON `ownedDashboardPorts`, null when the runtime holds no port or the lease file could not be read).

- [ ] **Step 1: Commit the design and plan docs**

Take the commit lease first (repo protocol), then:

```bash
git add docs/superpowers/specs/2026-12-11-workspaces-port-owner-badges-design.md docs/superpowers/plans/2026-12-11-workspaces-port-owner-badges.md
git commit -m "docs: add workspaces port-owner badges design and plan"
```

Release the lease after the commit.

- [ ] **Step 2: Write the failing tests** in `CoordinatorControllerTests.cs`

Add `using Eling.Backend.Bootstrap;` to the usings. Add two fields and initialize them in `InitializeAsync` (after `_registry` is created), registering the store so every test in the class reads a temp lease file instead of the machine's:

```csharp
private DashboardOwnerLeaseStore _leaseStore = null!;
private string _leasePath = null!;

// inside InitializeAsync, before builder.Build():
_leasePath = Path.Combine(_root, "dashboard-owner-lease.json");
_leaseStore = new DashboardOwnerLeaseStore(_leasePath);
builder.Services.AddSingleton(_leaseStore);
```

Add the helper and the three tests at the end of the class:

```csharp
private static int[] PortsOf(JsonElement entry) =>
    entry.TryGetProperty("ownedDashboardPorts", out var ports) && ports.ValueKind == JsonValueKind.Array
        ? ports.EnumerateArray().Select(p => p.GetInt32()).ToArray()
        : [];

/// <summary>
/// Ownership is a machine-wide fact in the lease file: a workspace running
/// both eling (4317) and eling dev (4417) carries both ports on one card,
/// each on the runtime whose PID holds it.
/// </summary>
[Fact]
public async Task AllProcesses_MarksEveryLeaseHolderWithItsOwnPort()
{
    var workspace = Workspace("two-ports");
    await _leaseStore.TryAcquireAsync(4317, 704, startTicks: 0);
    await _leaseStore.TryAcquireAsync(4417, 501, startTicks: 0);
    _registry.Register(Registration(workspace, 704));
    _registry.Register(Registration(workspace, 501));

    var all = await GetAsync("/api/coordinator/runtimes?allProcesses=true");

    var byPid = all.ToDictionary(e => e.GetProperty("processId").GetInt32());
    Assert.Equal(new[] { 4317 }, PortsOf(byPid[704]));
    Assert.Equal(new[] { 4417 }, PortsOf(byPid[501]));
}

/// <summary>
/// A lease whose heartbeat is past the hard grace belongs to a dead owner:
/// it must be swept, not attached to whichever process reused its PID.
/// </summary>
[Fact]
public async Task AllProcesses_DropsStaleLeaseInsteadOfMarkingItsPid()
{
    var workspace = Workspace("stale-lease");
    _registry.Register(Registration(workspace, 704));
    await File.WriteAllTextAsync(_leasePath, """
        {"leases":[{"leaseId":"01STALE","port":4417,"processId":704,"processStartTicks":0,
        "since":"2026-01-01T00:00:00+00:00","lastHeartbeat":"2026-01-01T00:00:00+00:00","ttlSeconds":30}]}
        """);

    var entries = await GetAsync("/api/coordinator/runtimes?allProcesses=true");

    Assert.Empty(PortsOf(Assert.Single(entries)));
}

/// <summary>
/// The extra badges are informational: an unreadable lease file must not
/// fail the runtime list, and the serving process still marks itself.
/// </summary>
[Fact]
public async Task GetRuntimesAsync_UnreadableLeaseFile_KeepsTheServingOwnerFields()
{
    var workspace = Workspace("lease-unreadable");
    _registry.Register(Registration(workspace, Environment.ProcessId));
    var unreadable = new DashboardOwnerLeaseStore(
        _leasePath,
        readFile: _ => throw new IOException("lease file unreadable"));
    var controller = new CoordinatorController(
        _registry,
        new MemoryChangeBroadcaster(),
        new Eling.Core.Workspaces.WorkspaceExpansionStore(Path.Combine(_root, "expansion.json")),
        leaseStore: unreadable);

    var response = await controller.GetRuntimesAsync(allProcesses: true);

    var ok = Assert.IsType<OkObjectResult>(response.Result);
    var entry = Assert.Single(Assert.IsAssignableFrom<IReadOnlyCollection<RuntimeInfoDto>>(ok.Value));
    Assert.True(entry.IsDashboardOwner);
    Assert.Equal(DashboardPort.Resolve(), entry.DashboardPort);
    Assert.Null(entry.OwnedDashboardPorts);
}
```

- [ ] **Step 3: Run the tests to verify they fail**

Run: `$env:ELING_OUTPUT_ROOT='.bin-plan'; dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~CoordinatorControllerTests"`

Expected: FAIL to compile - `ReadAllAsync` and `ownedDashboardPorts`/`OwnedDashboardPorts` do not exist yet.

- [ ] **Step 4: Add `ReadAllAsync` to `DashboardOwnerLeaseStore`**, right after `ReadAsync`:

```csharp
/// <summary>
/// Every live lease in the file. The workspaces page shows all dashboard
/// ports a workspace holds (eling and eling dev side by side), so a reader
/// needs ownership across processes, not for one port. Sweeps stale records
/// under the gate exactly like <see cref="ReadAsync"/>.
/// </summary>
public Task<IReadOnlyList<DashboardOwnerLease>> ReadAllAsync(CancellationToken ct = default)
    => Task.FromResult(WithGate<IReadOnlyList<DashboardOwnerLease>>(() =>
    {
        ct.ThrowIfCancellationRequested();
        var data = LoadCore();
        if (SweepStaleLocked(data, _timeProvider.GetUtcNow())) SaveCore(data);
        return data.Leases.ToList();
    }));
```

- [ ] **Step 5: Add the DTO field** at the end of `RuntimeInfoDto`'s parameter list:

```csharp
    string? RepositoryRoot = null,
    /// <summary>
    /// Dashboard ports this process holds, read from the machine-wide owner
    /// lease file - one workspace can run both eling (4317) and eling dev
    /// (4417). Null when it holds none, or when the lease file was unreadable.
    /// </summary>
    IReadOnlyList<int>? OwnedDashboardPorts = null)
```

- [ ] **Step 6: Wire the controller**

Add `DashboardOwnerLeaseStore? leaseStore = null` as the last constructor parameter, and the field below `_logger`:

```csharp
    private readonly DashboardOwnerLeaseStore _leaseStore =
        leaseStore ?? new DashboardOwnerLeaseStore(DashboardOwnerLeaseStore.DefaultFilePath);
```

In `GetRuntimesAsync`, before `var dtos = ...`:

```csharp
var ownedPortsByPid = await ReadOwnedPortsAsync(cancellationToken);
```

Inside the `with` expression, after `RepositoryRoot = ResolveRepositoryRoot(r),`:

```csharp
                OwnedDashboardPorts = ownedPortsByPid.GetValueOrDefault(r.ProcessId),
```

And the helper below `ResolveRepositoryRoot`:

```csharp
    /// <summary>
    /// Ports held per process, from the machine-wide owner lease file.
    /// Best-effort: an unreadable file must never fail the runtime list - it
    /// only loses the extra badges, while the serving process still marks
    /// itself through <c>isDashboardOwner</c>/<c>dashboardPort</c>.
    /// </summary>
    private async Task<Dictionary<int, int[]>> ReadOwnedPortsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var leases = await _leaseStore.ReadAllAsync(cancellationToken);
            return leases
                .Where(l => l.ProcessId > 0)
                .GroupBy(l => l.ProcessId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(l => l.Port).Distinct().Order().ToArray());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.LogDebug(ex, "Could not read dashboard owner leases; port badges fall back to the serving process only.");
            return [];
        }
    }
```

- [ ] **Step 7: Run the tests to verify they pass**

Run: `$env:ELING_OUTPUT_ROOT='.bin-plan'; dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~CoordinatorControllerTests"`

Expected: PASS, including the pre-existing `AllProcesses_MarksTheServingProcessAsOwner`.

- [ ] **Step 8: Commit**

Take the commit lease first, then:

```bash
git add src/backend/Eling.Backend/Bootstrap/DashboardOwnerLeaseStore.cs src/backend/Eling.Backend/Dtos/RuntimeInfoDto.cs src/backend/Eling.Backend/Controllers/CoordinatorController.cs tests/Eling.Backend.Tests/CoordinatorControllerTests.cs
git commit -m "feat(coordinator): expose every held dashboard port per runtime"
```

Release the lease after the commit.

---

### Task 2: Dashboard - one owner badge per held port

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/aggregate.ts`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/WorkspacesList.tsx:583-600,683-700`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/sorting.test.ts:27`
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/aggregate.test.ts`

**Interfaces:**
- Consumes: `ownedDashboardPorts?: number[] | null` from `GET /api/coordinator/runtimes` (Task 1), `dashboardPort` as fallback.
- Produces: `WorkspaceProcess.ownerPorts: number[]` and `WorkspaceGroup.ownerPorts: number[]` (replacing `ownerPort: number | null` in both).

- [ ] **Step 1: Write the failing test** in the new `aggregate.test.ts`:

```ts
import { describe, expect, it } from "vitest"

import { group, type RuntimeDto } from "./aggregate"

const runtime = (overrides: Partial<RuntimeDto>): RuntimeDto => ({
  processId: 1,
  headScopeRoot: "C:\\work\\demo",
  workspaceRoot: "C:\\work\\demo",
  codebaseEnabled: true,
  dataDirectory: "C:\\work\\demo\\.eling",
  startTime: "2026-01-01T00:00:00.000Z",
  mcpEnabled: true,
  mcpTransport: "stdio",
  lastHeartbeat: "2026-01-01T00:00:00.000Z",
  isAlive: true,
  isDashboardOwner: false,
  ...overrides,
})

describe("group owner ports", () => {
  it("collects every dashboard port the workspace's processes hold", () => {
    const groups = group([
      runtime({ processId: 10, isDashboardOwner: true, dashboardPort: 4317, ownedDashboardPorts: [4317] }),
      runtime({ processId: 20, ownedDashboardPorts: [4417] }),
    ])
    expect(groups).toHaveLength(1)
    expect(groups[0].ownerPorts).toEqual([4317, 4417])
  })

  it("falls back to the serving owner's port when the backend predates the lease list", () => {
    const groups = group([runtime({ processId: 10, isDashboardOwner: true, dashboardPort: 4317 })])
    expect(groups[0].ownerPorts).toEqual([4317])
  })

  it("never gives a port to a remembered workspace row", () => {
    const groups = group([runtime({ processId: 0, isAlive: false, ownedDashboardPorts: [4317] })])
    expect(groups[0].ownerPorts).toEqual([])
  })

  it("dedupes a port reported by two processes", () => {
    const groups = group([
      runtime({ processId: 10, ownedDashboardPorts: [4417] }),
      runtime({ processId: 20, ownedDashboardPorts: [4417] }),
    ])
    expect(groups[0].ownerPorts).toEqual([4417])
  })
})
```

- [ ] **Step 2: Run the test to verify it fails**

Run: `pnpm --filter eling-dashboard exec vitest run aggregate`

Expected: FAIL - `ownerPorts` does not exist on `WorkspaceGroup` (and `ownedDashboardPorts` is not on `RuntimeDto`).

- [ ] **Step 3: Update `aggregate.ts`**

Add `ownedDashboardPorts?: number[] | null` after `dashboardPort` in `RuntimeDto`. In `WorkspaceProcess` and `WorkspaceGroup`, replace `ownerPort: number | null` with `ownerPorts: number[]`. Add the helper above `group`:

```ts
/**
 * Every dashboard port a runtime holds: the lease-backed list when the
 * backend reports it, else the serving-owner port of an older backend.
 * Sorted and deduped so the badges are stable.
 */
function ownedPorts(r: RuntimeDto): number[] {
  const ports = r.ownedDashboardPorts?.length
    ? r.ownedDashboardPorts
    : r.dashboardPort != null
      ? [r.dashboardPort]
      : []
  return Array.from(new Set(ports)).sort((a, b) => a - b)
}
```

In the process mapping, replace `ownerPort: r.dashboardPort ?? null,` with `ownerPorts: ownedPorts(r),`. Replace `const ownerPort = processes.find((p) => p.owner)?.ownerPort ?? null` and the returned `ownerPort` with:

```ts
    const ownerPorts = Array.from(new Set(processes.flatMap((p) => p.ownerPorts))).sort((a, b) => a - b)
```

```ts
      ownerPorts,
```

- [ ] **Step 4: Run the test to verify it passes**

Run: `pnpm --filter eling-dashboard exec vitest run aggregate`

Expected: PASS (4 tests).

- [ ] **Step 5: Render one badge per port in `WorkspacesList.tsx`**

Replace the single `{g.ownerPort && (...)}` block with:

```tsx
{g.ownerPorts.map((port) => (
  <span
    key={port}
    className="inline-flex items-center gap-1 rounded-full bg-blue-500/10 px-2.5 py-0.5 text-xs font-medium text-blue-600 dark:text-blue-400"
    title={`Memegang port dashboard :${port}`}
  >
    owner · :{port}
  </span>
))}
```

In the drill-down row, after the PID span, add each process's ports and stop hardcoding 4417 in the label title:

```tsx
{p.ownerPorts.map((port) => (
  <span
    key={port}
    className="rounded-full bg-blue-500/10 px-1.5 py-0.5 text-[10px] font-medium text-blue-600 dark:text-blue-400"
    title={`Memegang port dashboard :${port}`}
  >
    :{port}
  </span>
))}
```

```tsx
title={
  p.owner
    ? `Serves this dashboard page${p.ownerPorts.length ? ` (port ${p.ownerPorts.map((port) => `:${port}`).join(", ")})` : ""}`
    : "MCP-only session attached to the workspace"
}
```

- [ ] **Step 6: Update the sorting fixture**

In `sorting.test.ts`, replace `ownerPort: null,` with `ownerPorts: [],`.

- [ ] **Step 7: Type-check**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`

Expected: exits 0, no output. (Never `pnpm build` while 4427 runs.)

- [ ] **Step 8: Visual check on the dev server**

With the 4427 dev server and the 4417 dev backend running (dotnet watch rebuilds the backend after Task 1), open `http://localhost:4427/dashboard/workspaces` in the OpenChamber browser panel. Expected: the eling-agent card shows two blue badges, `owner · :4317` and `owner · :4417`; expanding the process list shows `:4317` on PID 19160 and `:4417` on PID 40940. If the dev backend has not rebuilt, note it and rely on the unit tests - do not kill the dev servers.

- [ ] **Step 9: Run the dashboard test suite**

Run: `pnpm --filter eling-dashboard test`

Expected: all tests PASS, including `aggregate` and `sorting`.

- [ ] **Step 10: Commit**

Take the commit lease first, then:

```bash
git add src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/aggregate.ts src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/aggregate.test.ts src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/WorkspacesList.tsx src/frontend/Eling.Dashboard/src/app/dashboard/workspaces/sorting.test.ts
git commit -m "feat(dashboard): show every dashboard port a workspace holds"
```

Release the lease after the commit.
