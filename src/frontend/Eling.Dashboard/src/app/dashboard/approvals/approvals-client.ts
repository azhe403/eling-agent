import { apiFetch } from "@/lib/api"

/**
 * The dashboard side of the shared tool-approval queue
 * (`/api/db-approvals` on the dashboard host): the waiting requests, the
 * active auto-allow grants and the machine-wide wait limit, plus the
 * decisions a person makes on them.
 *
 * The types mirror the backend DTOs. A request's payload is the requester's
 * own JSON object text, capped at 1 KB; nothing here interprets it beyond
 * the optional known fields the card renders.
 */

/** How the backend spells a connection's environment. */
export type ApprovalEnvironment = "Development" | "Staging" | "Production"

/** One agent tool call waiting for a person. Mirrors `ToolApprovalRequest`. */
export type ApprovalRequest = {
  id: string
  kind: string
  operation: string
  connectionId: string
  connectionName: string
  environment: ApprovalEnvironment
  reason: string
  /** The requester's JSON object text: known fields when it parses, raw otherwise. */
  payload: string
  status: string
  createdAt: string
  heartbeatAt: string
  decidedAt: string | null
  approval: string | null
}

/** One auto-allow grant: operations on a connection until `expiresAt`; a connection may hold several. Mirrors `ToolApprovalGrant`. */
export type ApprovalGrant = {
  connectionId: string
  operations: string[]
  expiresAt: string
  createdAt: string
}

/** The machine-wide wait limit in seconds (10-300). */
export type ApprovalSettings = { waitSeconds: number }

/** What `GET /api/db-approvals` answers. */
export type ApprovalSnapshot = {
  requests: ApprovalRequest[]
  grants: ApprovalGrant[]
  settings: ApprovalSettings
}

/** Sent only with a write-access save on a read-only connection: `false` turns the flag off. */
export type ReadOnlyClear = { readOnly?: false }

/** The subset of a database connection this page reads. */
export type ApprovalConnection = {
  id: string
  name: string
  provider: string
  environment: ApprovalEnvironment
  /** Per-operation Redis mutation permissions; absent means off. */
  allowRedisSet?: boolean
  allowRedisExpire?: boolean
  allowRedisDelete?: boolean
  /** The database refuses writes; no SQL grant can apply. */
  readOnly?: boolean
  /** Per-operation SQL write permissions for the agent; absent means off. */
  allowAgentInsert?: boolean
  allowAgentUpdate?: boolean
  allowAgentDelete?: boolean
  /** CREATE and ALTER; anything that drops needs `allowAgentDrop`. */
  allowAgentDdl?: boolean
  allowAgentDrop?: boolean
  /** RabbitMQ publish and consume permissions; absent means off. */
  allowRabbitMqPublish?: boolean
  allowRabbitMqConsume?: boolean
}

/** An auto-allow window: how long it stays open and which operations it covers. */
export type AutoAllow = { minutes: number; operations: string[] }

/** The operation names a Redis request carries and a grant may name. */
export type RedisOperation = "redis.set" | "redis.expire" | "redis.delete"

/** The RabbitMQ operations a request carries. Only publish can be granted: the server never auto-allows a consume. */
export type RabbitMqOperation = "rmq.publish" | "rmq.consume"

/**
 * Whether approving cannot be undone, so the request reads differently. A DDL
 * request says so in its payload (anything that drops); one that cannot be read
 * counts as destructive.
 */
export function isDestructiveRequest({ operation, payload }: Pick<ApprovalRequest, "operation" | "payload">): boolean {
  if (operation === "db.ddl") return parsePayload(payload)?.destructive !== false
  return operation === "redis.delete" || operation === "db.delete" || operation === "mongo.delete" || operation === "rmq.consume"
}

/** The known fields a request payload may carry, when its text parses. */
export type ApprovalPayload = {
  key?: string
  database?: string | number
  ttlSeconds?: number
  persist?: boolean
  valuePreview?: string
  /** SQL writes: the verb, the statement as it will run, its limits and identity. */
  verb?: string
  sql?: string
  maxAffectedRows?: number
  identity?: string
  /** DDL: the statement drops something. */
  destructive?: boolean
  /** RabbitMQ: the vhost, the queue or exchange, and the message count of a consume. */
  vhost?: string
  target?: string
  count?: number
}

/**
 * The payload as an object, or null when the text is not a JSON object (the
 * card then shows the raw text). The fields are typed as expected but the
 * text is requester-supplied, so the card checks each type before rendering.
 */
export function parsePayload(text: string): ApprovalPayload | null {
  try {
    const value: unknown = JSON.parse(text)
    if (value === null || typeof value !== "object" || Array.isArray(value)) return null
    return value as ApprovalPayload
  } catch {
    return null
  }
}

/**
 * The Redis operations a connection may be auto-allowed: a Redis connection
 * that is neither Production nor read-only, and only the flags it allows.
 * The server refuses anything else, so the form never offers it.
 */
export function permittedRedisOperations(connection: ApprovalConnection): RedisOperation[] {
  if (connection.provider !== "Redis") return []
  if (connection.environment === "Production" || connection.readOnly) return []
  const permitted: RedisOperation[] = []
  if (connection.allowRedisSet) permitted.push("redis.set")
  if (connection.allowRedisExpire) permitted.push("redis.expire")
  if (connection.allowRedisDelete) permitted.push("redis.delete")
  return permitted
}

/**
 * The SQL operations a connection may be auto-allowed: a SQL connection that
 * is neither Production nor read-only, and only the operations its own
 * permission flags allow. A delete is never offered - it always asks.
 */
export function permittedSqlOperations(connection: ApprovalConnection): string[] {
  if (connection.environment === "Production" || connection.readOnly) return []
  if (!["Sqlite", "MySql", "PostgreSql"].includes(connection.provider)) return []
  const permitted: string[] = []
  if (connection.allowAgentInsert) permitted.push("db.insert")
  if (connection.allowAgentUpdate) permitted.push("db.update")
  // A grant for DDL still never covers a DROP: the tool always asks for one.
  if (connection.allowAgentDdl) permitted.push("db.ddl")
  return permitted
}

/**
 * The RabbitMQ operations a connection may be auto-allowed: only publish, and
 * only on a RabbitMQ connection that is neither Production nor read-only and
 * whose publish permission is on. A consume always asks, so it is never offered.
 */
export function permittedRabbitMqOperations(connection: ApprovalConnection): RabbitMqOperation[] {
  if (connection.provider !== "RabbitMq") return []
  if (connection.environment === "Production" || connection.readOnly) return []
  return connection.allowRabbitMqPublish ? ["rmq.publish"] : []
}

/**
 * The MongoDB operations a connection may be auto-allowed: no Production, no
 * read-only, and only what its own flags allow. Unlike SQL, a delete may be granted.
 */
export function permittedMongoOperations(connection: ApprovalConnection): string[] {
  if (connection.provider !== "MongoDb") return []
  if (connection.environment === "Production" || connection.readOnly) return []
  const permitted: string[] = []
  if (connection.allowAgentInsert) permitted.push("mongo.insert")
  if (connection.allowAgentUpdate) permitted.push("mongo.update")
  if (connection.allowAgentDelete) permitted.push("mongo.delete")
  return permitted
}

/** Providers with agent write operations; Elasticsearch has none. */
const AGENT_WRITE_PROVIDERS = ["Sqlite", "MySql", "PostgreSql", "Redis", "RabbitMq", "MongoDb"]

/** Whether agents have any write operation on this connection's provider. */
export function hasAgentWriteOperations(connection: ApprovalConnection): boolean {
  return AGENT_WRITE_PROVIDERS.includes(connection.provider)
}

const jsonBody = (method: string, body: unknown): RequestInit => ({
  method,
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
})

export const approvalsApi = {
  /** The pending queue, the active grants and the wait limit. */
  list: () => apiFetch<ApprovalSnapshot>("/api/db-approvals"),
  /** Registered connections, for the grant form's permissions and names. */
  connections: () => apiFetch<ApprovalConnection[]>("/api/databases"),
  /** Saves the agent's SQL/DDL write permissions - the same endpoint the Databases form uses. */
  setConnectionPermissions: (
    id: string,
    permissions: {
      allowAgentInsert: boolean
      allowAgentUpdate: boolean
      allowAgentDelete: boolean
      allowAgentDdl: boolean
      allowAgentDrop: boolean
    } & ReadOnlyClear,
  ) => apiFetch<ApprovalConnection>(`/api/databases/${encodeURIComponent(id)}`, jsonBody("PUT", permissions)),
  /** Saves the agent's RabbitMQ publish and consume permissions - the same endpoint the Databases form uses. */
  setRabbitMqPermissions: (
    id: string,
    permissions: { allowRabbitMqPublish: boolean; allowRabbitMqConsume: boolean } & ReadOnlyClear,
  ) => apiFetch<ApprovalConnection>(`/api/databases/${encodeURIComponent(id)}`, jsonBody("PUT", permissions)),
  /** Saves the agent's Redis Set, Expire and Delete permissions - the same endpoint the Databases form uses. */
  setRedisPermissions: (
    id: string,
    permissions: { allowRedisSet: boolean; allowRedisExpire: boolean; allowRedisDelete: boolean } & ReadOnlyClear,
  ) => apiFetch<ApprovalConnection>(`/api/databases/${encodeURIComponent(id)}`, jsonBody("PUT", permissions)),

  /** Approve one request; an auto-allow window opens with it when given. */
  approve: (id: string, autoAllow?: AutoAllow) =>
    apiFetch<ApprovalRequest>(
      `/api/db-approvals/${encodeURIComponent(id)}/approve`,
      jsonBody("POST", autoAllow ? { autoAllow } : {}),
    ),
  deny: (id: string) =>
    apiFetch<ApprovalRequest>(`/api/db-approvals/${encodeURIComponent(id)}/deny`, { method: "POST" }),
  /** Add this window as its own grant; it replaces one only when both name the same operations. */
  grant: (connectionId: string, window: AutoAllow) =>
    apiFetch<ApprovalGrant>(
      `/api/db-approvals/grants/${encodeURIComponent(connectionId)}`,
      jsonBody("PUT", window),
    ),
  /** Revoke only this row's grant, identified by its createdAt as the list answered it. */
  revoke: (grant: ApprovalGrant) =>
    apiFetch<void>(
      `/api/db-approvals/grants/${encodeURIComponent(grant.connectionId)}?createdAt=${encodeURIComponent(grant.createdAt)}`,
      { method: "DELETE" },
    ),
  saveSettings: (waitSeconds: number) =>
    apiFetch<ApprovalSettings>("/api/db-approvals/settings", jsonBody("PUT", { waitSeconds })),
}
