/**
 * How the connections panel arranges its list.
 *
 * The list itself stays server-arranged (sort/order); grouping only wraps the
 * already-ordered rows into folders, so a group never reorders what the
 * server decided. A group is a folder path: "work/aws/prod" nests, and a
 * folder folds. The group of a connection is either derived from its own
 * fields (provider, environment, host) or the folder the reader set on it,
 * which the backend stores with the connection.
 */

import type { DbConn } from "../types"

export const CONN_GROUP_MODES = ["flat", "provider", "environment", "host", "manual"] as const

export type ConnGroupMode = (typeof CONN_GROUP_MODES)[number]

export const DEFAULT_CONN_GROUP: ConnGroupMode = "flat"

export const CONN_GROUP_COPY: Record<ConnGroupMode, { label: string; title: string }> = {
  flat: {
    label: "Flat",
    title: "One list, in the order the server sorted it",
  },
  provider: {
    label: "Provider",
    title: "Grouped by the database provider",
  },
  environment: {
    label: "Env",
    title: "Grouped by environment: Development, Staging, Production, ReadOnly",
  },
  host: {
    label: "Host",
    title: "Grouped by the server each connection reaches",
  },
  manual: {
    label: "Manual",
    title: "Grouped by the folder set on each connection",
  },
}

/** The folder a connection without one falls under. */
export const UNGROUPED = "Ungrouped"

/** The mode a wire value names; an unknown value is the default, not an error. */
export const parseConnGroup = (value?: string | null): ConnGroupMode =>
  (CONN_GROUP_MODES as readonly string[]).includes(value ?? "")
    ? (value as ConnGroupMode)
    : DEFAULT_CONN_GROUP

/** The label a connection falls under in one mode; null means the mode has no groups. */
export const connGroupKey = (conn: DbConn, mode: ConnGroupMode): string | null => {
  switch (mode) {
    case "flat":
      return null
    case "provider":
      return conn.provider || "Unknown"
    case "environment":
      return conn.environment || "Unknown"
    case "host":
      // A SQLite connection reaches a file, not a server: it is grouped by
      // that fact rather than by an empty host.
      return conn.details?.host?.trim() || (conn.provider === "Sqlite" ? "Local files" : "Other")
    case "manual":
      return conn.group?.trim() || UNGROUPED
  }
}

/** One folder of the connection tree. */
export type ConnGroupNode = {
  /** The full path, e.g. "work/aws" - unique across the tree. */
  key: string
  /** The last segment, shown on the row. */
  label: string
  /** The connections that sit directly in this folder. */
  conns: DbConn[]
  children: ConnGroupNode[]
  /** Every connection in this folder and its subfolders. */
  count: number
}

/** A folder path split into its names: "work// aws/" is work, aws. */
const pathSegments = (raw: string): string[] =>
  raw
    .split("/")
    .map((segment) => segment.trim())
    .filter((segment) => segment.length > 0)

const insert = (nodes: ConnGroupNode[], segments: string[], conn: DbConn, prefix: string): void => {
  const [head, ...rest] = segments
  const key = prefix ? `${prefix}/${head}` : head
  let node = nodes.find((n) => n.key === key)
  if (!node) {
    node = { key, label: head, conns: [], children: [], count: 0 }
    nodes.push(node)
  }
  node.count += 1
  if (rest.length === 0) {
    node.conns.push(conn)
  } else {
    insert(node.children, rest, conn, key)
  }
}

/**
 * The connections arranged into a folder tree, in the order the server sent
 * them: a folder appears where its first member appears, and members keep
 * their relative order inside it.
 */
export const groupConnections = (conns: DbConn[], mode: ConnGroupMode): ConnGroupNode[] => {
  if (conns.length === 0) return []
  if (mode === "flat") {
    return [{ key: "all", label: "", conns, children: [], count: conns.length }]
  }

  const roots: ConnGroupNode[] = []
  for (const conn of conns) {
    const segments = pathSegments(connGroupKey(conn, mode) ?? UNGROUPED)
    insert(roots, segments.length > 0 ? segments : [UNGROUPED], conn, "")
  }
  return roots
}

/** One drawn line of the tree: a folder row, or a connection row. */
export type ConnTreeEntry =
  | { kind: "group"; node: ConnGroupNode; depth: number; open: boolean }
  | { kind: "conn"; conn: DbConn; depth: number }

/**
 * The tree flattened for rendering, with closed folders left out entirely.
 * The flat mode's single unnamed node contributes no row of its own, so the
 * list reads exactly as before.
 */
export const flattenGroups = (
  nodes: ConnGroupNode[],
  isClosed: (key: string) => boolean,
  depth = 0
): ConnTreeEntry[] => {
  const entries: ConnTreeEntry[] = []
  for (const node of nodes) {
    const open = !isClosed(node.key)
    if (node.label) entries.push({ kind: "group", node, depth, open })
    if (!open) continue
    for (const conn of node.conns) {
      entries.push({ kind: "conn", conn, depth: node.label ? depth + 1 : depth })
    }
    entries.push(...flattenGroups(node.children, isClosed, node.label ? depth + 1 : depth))
  }
  return entries
}
