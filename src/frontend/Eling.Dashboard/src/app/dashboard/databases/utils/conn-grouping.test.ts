import { describe, expect, it } from "vitest"

import {
  DEFAULT_CONN_GROUP,
  groupConnections,
  parseConnGroup,
} from "./conn-grouping"
import type { DbConn } from "../types"

const conn = (over: Partial<DbConn>): DbConn => ({
  id: over.name ?? "id",
  name: "conn",
  provider: "MySql",
  environment: "ReadOnly",
  hasConnectionString: true,
  allowAgentMutations: false,
  requireApprovalForMutations: true,
  createdAt: "2026-01-01T00:00:00Z",
  lastConnectedAt: null,
  ...over,
})

describe("parseConnGroup", () => {
  it("accepts every mode and falls back to the default", () => {
    expect(parseConnGroup("manual")).toBe("manual")
    expect(parseConnGroup("host")).toBe("host")
    expect(parseConnGroup("bogus")).toBe(DEFAULT_CONN_GROUP)
    expect(parseConnGroup(null)).toBe(DEFAULT_CONN_GROUP)
  })
})

describe("groupConnections", () => {
  const rows = [
    conn({ id: "1", name: "a", provider: "MySql", environment: "ReadOnly", details: { host: "db1", port: 3306, database: null, username: null, filePath: null } }),
    conn({ id: "2", name: "b", provider: "Sqlite", environment: "Development", details: { host: null, port: null, database: null, username: null, filePath: "x.db" } }),
    conn({ id: "3", name: "c", provider: "MySql", environment: "ReadOnly", details: { host: "db2", port: 3306, database: null, username: null, filePath: null } }),
    conn({ id: "4", name: "d", provider: "Redis", environment: "Development", details: { host: "db1", port: 6379, database: null, username: null, filePath: null } }),
  ]

  it("flat is one section with no label", () => {
    const groups = groupConnections(rows, "flat")
    expect(groups).toHaveLength(1)
    expect(groups[0].label).toBe("")
    expect(groups[0].conns.map((c) => c.name)).toEqual(["a", "b", "c", "d"])
  })

  it("provider groups keep first-appearance order and member order", () => {
    const groups = groupConnections(rows, "provider")
    expect(groups.map((g) => g.label)).toEqual(["MySql", "Sqlite", "Redis"])
    expect(groups[0].conns.map((c) => c.name)).toEqual(["a", "c"])
  })

  it("environment groups", () => {
    const groups = groupConnections(rows, "environment")
    expect(groups.map((g) => g.label)).toEqual(["ReadOnly", "Development"])
  })

  it("host groups a SQLite connection under Local files and a hostless one under Other", () => {
    const groups = groupConnections(rows, "host")
    expect(groups.map((g) => g.label)).toEqual(["db1", "Local files", "db2"])
    const orphan = conn({ id: "9", name: "z", provider: "MySql", details: null })
    expect(groupConnections([orphan], "host")[0].label).toBe("Other")
  })

  it("manual groups by the stored folder, with a fallback for none", () => {
    const withFolders = [
      conn({ id: "1", name: "a", group: "work" }),
      conn({ id: "2", name: "b", group: null }),
      conn({ id: "3", name: "c", group: " work " }),
    ]
    const groups = groupConnections(withFolders, "manual")
    expect(groups.map((g) => g.label)).toEqual(["work", "Ungrouped"])
    expect(groups[0].conns.map((c) => c.name)).toEqual(["a", "c"])
  })

  it("an empty list is no sections, in every mode", () => {
    for (const mode of ["flat", "provider", "environment", "host", "manual"] as const) {
      expect(groupConnections([], mode)).toEqual([])
    }
  })
})
