/**
 * How the connections panel arranges its list.
 *
 * The list itself stays server-arranged (sort/order); grouping only wraps the
 * already-ordered rows into sections, so a group never reorders what the
 * server decided. The group of a connection is either derived from its own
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
      return conn.group?.trim() || "Ungrouped"
  }
}

/** One section of the list. */
export type ConnGroup = {
  key: string
  label: string
  conns: DbConn[]
}

/**
 * The connections arranged into sections, in the order the server sent them:
 * a group appears where its first member appears, and members keep their
 * relative order inside it.
 */
export const groupConnections = (conns: DbConn[], mode: ConnGroupMode): ConnGroup[] => {
  if (conns.length === 0) return []
  if (mode === "flat") return [{ key: "all", label: "", conns }]

  const groups = new Map<string, ConnGroup>()
  for (const conn of conns) {
    const key = connGroupKey(conn, mode) ?? "Ungrouped"
    const existing = groups.get(key)
    if (existing) {
      existing.conns.push(conn)
    } else {
      groups.set(key, { key, label: key, conns: [conn] })
    }
  }
  return [...groups.values()]
}
