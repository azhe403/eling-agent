import { describe, expect, it } from "vitest"

import {
  DEFAULT_CONN_GROUP,
  flattenGroups,
  groupConnections,
  parseConnGroup,
} from "./conn-grouping"
import type { DbConn } from "../types"

const conn = (over: Partial<DbConn>): DbConn => ({
  id: over.name ?? "id",
  name: "conn",
  provider: "MySql",
  environment: "Development",
  hasConnectionString: true,
  allowAgentMutations: false,
  requireApprovalForMutations: true,
  createdAt: "2026-01-01T00:00:00Z",
  lastConnectedAt: null,
  ...over,
})

const rows = [
  conn({ id: "1", name: "a", provider: "MySql", environment: "Production", details: { host: "db1", port: 3306, database: null, username: null, filePath: null } }),
  conn({ id: "2", name: "b", provider: "Sqlite", environment: "Development", details: { host: null, port: null, database: null, username: null, filePath: "x.db" } }),
  conn({ id: "3", name: "c", provider: "MySql", environment: "Production", details: { host: "db2", port: 3306, database: null, username: null, filePath: null } }),
  conn({ id: "4", name: "d", provider: "Redis", environment: "Development", details: { host: "db1", port: 6379, database: null, username: null, filePath: null } }),
]

describe("parseConnGroup", () => {
  it("accepts every mode and falls back to the default", () => {
    expect(parseConnGroup("manual")).toBe("manual")
    expect(parseConnGroup("host")).toBe("host")
    expect(parseConnGroup("bogus")).toBe(DEFAULT_CONN_GROUP)
    expect(parseConnGroup(null)).toBe(DEFAULT_CONN_GROUP)
  })
})

describe("groupConnections", () => {
  it("flat is one unnamed folder holding every row in order", () => {
    const nodes = groupConnections(rows, "flat")
    expect(nodes).toHaveLength(1)
    expect(nodes[0].label).toBe("")
    expect(nodes[0].conns.map((c) => c.name)).toEqual(["a", "b", "c", "d"])
    expect(nodes[0].count).toBe(4)
  })

  it("provider folders keep first-appearance order and member order", () => {
    const nodes = groupConnections(rows, "provider")
    expect(nodes.map((n) => n.label)).toEqual(["MySql", "Sqlite", "Redis"])
    expect(nodes[0].conns.map((c) => c.name)).toEqual(["a", "c"])
    expect(nodes[0].count).toBe(2)
  })

  it("environment folders", () => {
    expect(groupConnections(rows, "environment").map((n) => n.label)).toEqual(["Production", "Development"])
  })

  it("host folders put a SQLite connection under Local files and a hostless one under Other", () => {
    expect(groupConnections(rows, "host").map((n) => n.label)).toEqual(["db1", "Local files", "db2"])
    const orphan = conn({ id: "9", name: "z", provider: "MySql", details: null })
    expect(groupConnections([orphan], "host")[0].label).toBe("Other")
  })

  it("a manual folder path nests, and a folder's count covers its subtree", () => {
    const withFolders = [
      conn({ id: "1", name: "a", group: "work/aws/prod" }),
      conn({ id: "2", name: "b", group: "work/aws/dev" }),
      conn({ id: "3", name: "c", group: "work" }),
      conn({ id: "4", name: "d", group: null }),
    ]
    const nodes = groupConnections(withFolders, "manual")

    expect(nodes.map((n) => n.label)).toEqual(["work", "Ungrouped"])
    const work = nodes[0]
    expect(work.count).toBe(3)
    // The connection assigned to the parent sits beside the subfolders.
    expect(work.conns.map((c) => c.name)).toEqual(["c"])
    expect(work.children.map((n) => n.label)).toEqual(["aws"])
    const aws = work.children[0]
    expect(aws.count).toBe(2)
    expect(aws.children.map((n) => n.label)).toEqual(["prod", "dev"])
    expect(nodes[1].conns.map((c) => c.name)).toEqual(["d"])
  })

  it("ignores empty path segments", () => {
    const nodes = groupConnections([conn({ id: "1", group: "/ work // aws / " })], "manual")
    expect(nodes[0].label).toBe("work")
    expect(nodes[0].children[0].label).toBe("aws")
  })

  it("an empty list is no folders, in every mode", () => {
    for (const mode of ["flat", "provider", "environment", "host", "manual"] as const) {
      expect(groupConnections([], mode)).toEqual([])
    }
  })
})

describe("flattenGroups", () => {
  const nodes = groupConnections(
    [
      conn({ id: "1", name: "a", group: "work/aws" }),
      conn({ id: "2", name: "b", group: "work" }),
      conn({ id: "3", name: "c", group: "home" }),
    ],
    "manual"
  )

  it("draws folders, their rows and their children in order", () => {
    const entries = flattenGroups(nodes, () => false)
    expect(
      entries.map((e) =>
        e.kind === "group" ? `g:${e.node.key}@${e.depth}` : `c:${e.conn.name}@${e.depth}`
      )
    ).toEqual(["g:work@0", "c:b@1", "g:work/aws@1", "c:a@2", "g:home@0", "c:c@1"])
  })

  it("a closed folder hides its rows and everything under it", () => {
    const entries = flattenGroups(nodes, (key) => key === "work")
    expect(entries.map((e) => (e.kind === "group" ? `g:${e.node.key}` : `c:${e.conn.name}`))).toEqual([
      "g:work",
      "g:home",
      "c:c",
    ])
    const work = entries[0]
    expect(work.kind === "group" && work.open).toBe(false)
  })

  it("flat mode contributes no folder row", () => {
    const flat = groupConnections([conn({ id: "1", name: "a" })], "flat")
    const entries = flattenGroups(flat, () => false)
    expect(entries).toHaveLength(1)
    expect(entries[0]).toEqual({ kind: "conn", conn: expect.objectContaining({ name: "a" }), depth: 0 })
  })
})
