# Design: Port-owner badges per workspace (multi-port)

**Date:** 2026-12-11
**Status:** Approved
**Scope:** `CoordinatorController.GetRuntimesAsync`, `RuntimeInfoDto`, `DashboardOwnerLeaseStore`, Workspaces page (`aggregate.ts`, `WorkspacesList.tsx`). No changes to the desktop app.

## Intent

The Workspaces page marks only the process serving the currently open page as owner (`owner · :4317` on 4317, `owner · :4417` on 4417). One workspace commonly runs several Eling instances at once (eling dev on 4417 and the global eling on 4317), so the card should show every dashboard port the workspace's instances hold. The authoritative record already exists: `~/.local/share/eling/dashboard-owner-lease.json` holds one lease per port with the owning PID (verified today: 4317 -> PID 19160, 4417 -> PID 40940, both for eling-agent).

## Goals / non-goals

- Goal: on the Workspaces card, show one badge per dashboard port owned by any instance of that workspace (`owner · :4317`, `owner · :4417`), regardless of which port served the page.
- Goal: keep the current perspective fields (`isDashboardOwner`, `dashboardPort`) intact for every existing consumer (desktop app, home page).
- Non-goal: port 4427 (Next dev server) - not an Eling runtime, has no lease or registration; it needs a separate mechanism if wanted later.
- Non-goal: changing which process actually owns a port - lease mechanics unchanged.

## Approaches considered

1. Read all owner leases in the backend and expose them per runtime (picked). Small, uses the record that already decides ownership, no port probing.
2. Store the owned port in the runtime registry - duplicates ownership into a liveness store and needs updates on every peer promotion.
3. Probe ports from the backend - still needs the port list (which only the lease file has) plus OS-level PID lookup.

## Design

Backend:

- `DashboardOwnerLeaseStore` gains `ReadAllAsync(CancellationToken)`: under the existing mutex, load, sweep stale records (persist when swept), return every lease (port + PID).
- `RuntimeInfoDto` gains `OwnedDashboardPorts` (JSON `ownedDashboardPorts`, int array, default empty).
- `CoordinatorController.GetRuntimesAsync` reads all leases once (best-effort: on failure every runtime keeps an empty list and the page falls back to today's single marker) and fills each runtime's `ownedDashboardPorts` by matching `ProcessId`. Existing fields keep their current meaning.

Frontend:

- `aggregate.ts`: read `ownedDashboardPorts`; per group collect the union across processes, sorted ascending, in a new `ownerPorts: number[]` (replacing `ownerPort`, with a fallback to `dashboardPort` when the list is empty so an older backend still renders one badge).
- `WorkspacesList.tsx`: render one badge per port, same style and title (`Memegang port dashboard :{port}`).

Tests:

- Backend: `CoordinatorControllerTests` - a temp lease store seeded with two leases (two PIDs, ports 4317/4417) marks each runtime with its port; an unreadable or missing lease file leaves the response as today.
- Frontend: `aggregate` test - two processes in one workspace owning 4317 and 4417 produce `ownerPorts: [4317, 4417]`; a process with no port produces an empty list; update the `sorting.test.ts` fixture.

Edge cases:

- PID reuse: the lease carries process start ticks but the runtime registry does not; matching is by PID. A stale lease is swept by TTL, so the window is small - accepted.
- Deduped mode (`allProcesses=false`): only one row per workspace survives, so at most one port shows; the Workspaces page always requests `allProcesses=true`.

## Left to the builder

- Exact store injection for tests (constructor parameter vs DI registration).
- Whether the per-process drill-down rows also show their port (nice-to-have, same data).
