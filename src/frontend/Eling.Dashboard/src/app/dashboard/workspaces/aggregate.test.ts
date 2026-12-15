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
