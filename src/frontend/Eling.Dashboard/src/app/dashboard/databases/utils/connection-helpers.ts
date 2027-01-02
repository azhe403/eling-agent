/**
 * Connection helpers: deriving names, building payloads, validating ports.
 *
 * These are pure functions, so they can be unit-tested without a browser.
 */

import type { DbConn, ManualPayload } from "../types"

/** Per-provider default ports, for the name derivation's port suffix. */
export const DEFAULT_PORTS: Record<string, number> = {
  MySql: 3306,
  PostgreSql: 5432,
  Redis: 6379,
  MongoDb: 27017,
}

/** The name a connection gets when nobody typed one. */
export const deriveConnectionName = (
  provider: string,
  host: string,
  port: string,
  database: string,
  filePath: string,
): string => {
  if (provider === "Sqlite") {
    const file = filePath.trim().split(/[\\/]/).filter(Boolean).pop() ?? ""
    const base = file.replace(/\.[^.]+$/, "")
    return base ? `${base}@local` : ""
  }
  const h = host.trim()
  if (!h) return ""
  const p = port.trim()
  const portSuffix = p && Number(p) !== (DEFAULT_PORTS[provider] ?? 3306) ? `:${p}` : ""
  const db = database.trim()
  return db ? `${db}@${h}${portSuffix}` : `${h}${portSuffix}`
}

/**
 * Whether a connection is server-level: it names no database, so it reaches
 * every database on the server.
 */
export const isServerLevel = (provider: string, database: string): boolean =>
  provider !== "Sqlite" && database.trim() === ""

/** The fields a person typed, in the shape the backend builds a string from. */
export const manualPayload = (
  provider: string,
  host: string,
  port: string,
  database: string,
  username: string,
  password: string,
  filePath: string,
): ManualPayload =>
  provider === "Sqlite"
    ? { filePath: filePath.trim() || null, host: null, port: null, database: null, username: null, password: null }
    : {
        host: host.trim() || null,
        port: port.trim() ? Number(port.trim()) : null,
        database: provider === "RabbitMq" ? null : database.trim() || null,

        username: username.trim() || null,
        password: password.length > 0 ? password : null,
        filePath: null,
      }

/** True when the port is a number a socket can actually use. */
export const isValidPort = (port: string): boolean => {
  const trimmed = port.trim()
  if (!trimmed) return true
  if (!/^\d+$/.test(trimmed)) return false
  const value = Number(trimmed)
  return value >= 1 && value <= 65535
}

/** A value short enough to sit next to its column name in a toast. */
export const shortValue = (value: string): string =>
  value.length > 120 ? `${value.slice(0, 120)}…` : value

/** The provider identifier for a connection. */
export const providerLabel = (provider: string): string => {
  switch (provider) {
    case "Sqlite": return "SQLite"
    case "MySql": return "MySQL"
    case "Redis": return "Redis"
    case "PostgreSql": return "PostgreSQL"
    case "MongoDb": return "MongoDB"
    default: return provider
  }
}

/** Whether a connection is Redis. */
export const isRedis = (conn: DbConn | null | undefined): boolean =>
  conn?.provider === "Redis"

/** Whether a connection is MySQL. */
export const isMySql = (conn: DbConn | null | undefined): boolean =>
  conn?.provider === "MySql"

/** Whether a connection is PostgreSQL. */
export const isPostgreSql = (conn: DbConn | null | undefined): boolean =>
  conn?.provider === "PostgreSql"

/** The quote character for an identifier on a connection. */
export const quoteChar = (conn: DbConn | null | undefined): string =>
  isMySql(conn) ? "`" : '"'

/** Quote an identifier for a connection. */
export const quoteIdent = (name: string, conn: DbConn | null | undefined): string => {
  const q = quoteChar(conn)
  return q + name.replace(new RegExp(q, "g"), q + q) + q
}

/**
 * Quote a value literal for SQL. Text keeps its quotes also when it looks like a
 * number: MySQL compares `code = 12` as numbers, which matches "12abc" too. It also
 * reads a backslash as an escape, so one at the end would swallow the closing quote.
 */
export const sqlQuote = (v: unknown, conn: DbConn | null | undefined): string => {
  if (v === null || v === undefined) return "NULL"
  if (typeof v === "number" && Number.isFinite(v)) return String(v)
  if (typeof v === "boolean") return v ? "1" : "0"
  const s = isMySql(conn) ? String(v).replace(/\\/g, "\\\\") : String(v)
  return "'" + s.replace(/'/g, "''") + "'"
}

/** Build a WHERE clause from a row's primary key values. */
export const buildWherePk = (
  row: unknown[],
  columns: string[],
  pkColumnNames: string[],
  conn: DbConn | null | undefined,
): string => {
  if (pkColumnNames.length === 0) return ""
  return pkColumnNames
    .map((pk) => {
      const idx = columns.indexOf(pk)
      const v = row[idx]
      return v === null || v === undefined ? `${quoteIdent(pk, conn)} IS NULL` : `${quoteIdent(pk, conn)} = ${sqlQuote(v, conn)}`
    })
    .join(" AND ")
}

/** The API base path. */
export const API = "/api/databases"
/**
 * RabbitMQ and MongoDB have no SQL surface. The SQL permission options and the
 * file browser do not apply to them. MongoDB keeps the database field: it names
 * the database to open. Other providers are unchanged by these helpers.
 */
export const showSqlPermissionOptions = (provider: string): boolean =>
  provider !== "RabbitMq" && provider !== "MongoDb"

/** MongoDB takes document writes only: insert, update and delete, with no create, alter or drop. */
export const showDocumentPermissionOptions = (provider: string): boolean => provider === "MongoDb"

export const showDatabaseField = (provider: string): boolean => provider !== "RabbitMq"

export const showBrowseFile = (provider: string): boolean =>
  provider !== "RabbitMq" && provider !== "MongoDb"

/** The agent permission flags a request may carry: none for RabbitMQ, only insert, update and delete for MongoDB. */
export const sqlPermissionFlagsFor = (
  provider: string,
  flags: {
    allowAgentMutations: boolean
    allowAgentInsert: boolean
    allowAgentUpdate: boolean
    allowAgentDelete: boolean
    allowAgentDdl: boolean
    allowAgentDrop: boolean
  },
): typeof flags => {
  if (provider !== "RabbitMq" && provider !== "MongoDb") return flags
  const documents = showDocumentPermissionOptions(provider)
  return {
    allowAgentMutations: false,
    allowAgentInsert: documents && flags.allowAgentInsert,
    allowAgentUpdate: documents && flags.allowAgentUpdate,
    allowAgentDelete: documents && flags.allowAgentDelete,
    allowAgentDdl: false,
    allowAgentDrop: false,
  }
}

/** The port of the RabbitMQ HTTP management API, the one this form needs (5672 is AMQP). */
export const RABBITMQ_MANAGEMENT_PORT = "15672"

/** Default ports of the other providers: a port left at one of these by an earlier provider is not typed for RabbitMQ. */
const OTHER_PROVIDER_PORTS = new Set(["3306", "5432", "6379", "9200", "5672", "5671", "27017"])

/**
 * The port field after the provider changes. Switching to RabbitMQ fills the
 * management port when the field is blank or still holds another provider's
 * default; a port the person typed is kept. Other providers are unchanged.
 */
export const portForProviderChange = (nextProvider: string, currentPort: string): string => {
  if (nextProvider !== "RabbitMq") return currentPort
  const typed = currentPort.trim()
  return typed === "" || OTHER_PROVIDER_PORTS.has(typed) ? RABBITMQ_MANAGEMENT_PORT : currentPort
}
