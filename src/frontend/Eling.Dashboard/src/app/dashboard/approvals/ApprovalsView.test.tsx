import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react"

import { ApprovalsView } from "./ApprovalsView"
import type { ApprovalGrant } from "./approvals-client"

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ children, label }: { children?: React.ReactNode; label: string }) => (
    <header>
      <span>{label}</span>
      {children}
    </header>
  ),
}))

/**
 * Coverage for the approval queue page: the fields a waiting request shows,
 * the delete tone, the two decisions reaching the API, and the grant form
 * offering only what a connection permits. The API is stubbed at fetch, so
 * the real client wrappers (URLs and methods) are exercised too.
 */

const envelope = (data: unknown) => JSON.stringify({ code: "ok", message: "ok", data })

const request = (overrides: Record<string, unknown>) => ({
  id: "req-set",
  kind: "redis",
  operation: "redis.set",
  connectionId: "conn-dev",
  connectionName: "Redis Dev",
  environment: "Development",
  reason: "store the session token",
  payload: JSON.stringify({ key: "session:42", database: 0, ttlSeconds: 60, persist: false, valuePreview: "tok…" }),
  status: "pending",
  createdAt: "2026-12-08T10:00:00Z",
  heartbeatAt: "2026-12-08T10:00:10Z",
  decidedAt: null,
  approval: null,
  ...overrides,
})

const setRequest = request({})
const deleteRequest = request({
  id: "req-del",
  operation: "redis.delete",
  connectionId: "conn-prod",
  connectionName: "Redis Prod",
  environment: "Production",
  reason: "drop the stale key",
  payload: JSON.stringify({ key: "stale:1" }),
})
const rawRequest = request({
  id: "req-raw",
  operation: "redis.expire",
  connectionId: "conn-dev",
  connectionName: "Redis Dev",
  reason: "shorten the TTL",
  payload: "ttlSeconds=30 key=session:42",
})

const publishRequest = request({
  id: "req-rmq-pub",
  kind: "rabbitmq",
  operation: "rmq.publish",
  connectionId: "conn-rmq",
  connectionName: "Rabbit Dev",
  reason: "re-send the order event",
  payload: JSON.stringify({ vhost: "/", target: "orders", valuePreview: "{\"id\":1}" }),
})
const consumeRequest = request({
  id: "req-rmq-con",
  kind: "rabbitmq",
  operation: "rmq.consume",
  connectionId: "conn-rmq",
  connectionName: "Rabbit Dev",
  reason: "read the stuck message",
  payload: JSON.stringify({ vhost: "/", target: "orders", count: 1 }),
})

const snapshot = {
  requests: [setRequest, deleteRequest, rawRequest, publishRequest, consumeRequest],
  grants: [] as ApprovalGrant[],
  settings: { waitSeconds: 50 },
}

const connections = [
  {
    id: "conn-dev",
    name: "Redis Dev",
    provider: "Redis",
    environment: "Development",
    allowRedisSet: true,
    allowRedisExpire: true,
    allowRedisDelete: true,
  },
  {
    id: "conn-prod",
    name: "Redis Prod",
    provider: "Redis",
    environment: "Production",
    allowRedisSet: true,
    allowRedisExpire: true,
    allowRedisDelete: true,
  },
  {
    id: "conn-ro",
    name: "Redis NoWrite",
    provider: "Redis",
    environment: "Development",
    allowRedisSet: false,
    allowRedisExpire: false,
    allowRedisDelete: false,
  },
  {
    id: "conn-sql",
    name: "Pg NoWrite",
    provider: "PostgreSql",
    environment: "Development",
    allowAgentInsert: false,
    allowAgentUpdate: false,
    allowAgentDelete: false,
    allowAgentDdl: false,
    allowAgentDrop: false,
  },
  {
    id: "conn-redis-off",
    name: "Redis Off",
    provider: "Redis",
    environment: "Development",
    allowRedisSet: false,
    allowRedisExpire: false,
    allowRedisDelete: false,
  },
  {
    id: "conn-redis-ro",
    name: "Redis Locked",
    provider: "Redis",
    environment: "Development",
    readOnly: true,
    allowRedisSet: true,
    allowRedisExpire: true,
    allowRedisDelete: true,
  },
  {
    id: "conn-redis-idle",
    name: "Redis Idle",
    provider: "Redis",
    environment: "Development",
    allowRedisSet: false,
    allowRedisExpire: false,
    allowRedisDelete: false,
  },
  {
    id: "conn-es",
    name: "Search Dev",
    provider: "Elasticsearch",
    environment: "Development",
  },
  {
    id: "conn-mongo",
    name: "Mongo Dev",
    provider: "MongoDb",
    environment: "Development",
    allowAgentInsert: true,
    allowAgentUpdate: true,
    allowAgentDelete: true,
  },
  {
    id: "conn-mongo-off",
    name: "Mongo Off",
    provider: "MongoDb",
    environment: "Development",
  },
  {
    id: "conn-redis-sealed",
    name: "Redis Sealed",
    provider: "Redis",
    environment: "Development",
    readOnly: true,
    allowRedisSet: false,
    allowRedisExpire: false,
    allowRedisDelete: false,
  },
  {
    id: "conn-pg-sealed",
    name: "Pg Sealed",
    provider: "PostgreSql",
    environment: "Development",
    readOnly: true,
    allowAgentInsert: true,
    allowAgentUpdate: false,
    allowAgentDelete: false,
    allowAgentDdl: false,
    allowAgentDrop: false,
  },
  {
    id: "conn-rmq-sealed",
    name: "Rabbit Sealed",
    provider: "RabbitMq",
    environment: "Development",
    readOnly: true,
    allowRabbitMqPublish: true,
    allowRabbitMqConsume: false,
  },
  {
    id: "conn-long",
    name: "stg_reference@dev-app-mysql-very-long-connection-name",
    provider: "MySql",
    environment: "Development",
  },
  {
    id: "conn-rmq",
    name: "Rabbit Dev",
    provider: "RabbitMq",
    environment: "Development",
    allowRabbitMqPublish: true,
    allowRabbitMqConsume: true,
  },
  {
    id: "conn-rmq-off",
    name: "Rabbit Off",
    provider: "RabbitMq",
    environment: "Development",
    allowRabbitMqPublish: false,
    allowRabbitMqConsume: false,
  },
  {
    id: "conn-rmq-prod",
    name: "Rabbit Prod",
    provider: "RabbitMq",
    environment: "Production",
    allowRabbitMqPublish: true,
    allowRabbitMqConsume: true,
  },
]

type Call = { url: string; method: string }

/** Opens the Connection Select and picks the option by its visible label. */
async function chooseConnection(name: RegExp) {
  fireEvent.click(screen.getByRole("combobox", { name: "Connection" }))
  const option = await screen.findByRole("option", { name })
  fireEvent.pointerDown(option, { button: 0, pointerType: "mouse" })
  fireEvent.pointerUp(option, { button: 0, pointerType: "mouse" })
  fireEvent.click(option)
}
let calls: Call[] = []
let bodies: Array<{ url: string; body: unknown }> = []

beforeEach(() => {
  calls = []
  bodies = []
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? "GET"
      calls.push({ url, method })
      if (typeof init?.body === "string") bodies.push({ url, body: JSON.parse(init.body) as unknown })
      const ok = (data: unknown) =>
        new Response(envelope(data), { status: 200, headers: { "Content-Type": "application/json" } })
      if (url === "/api/db-approvals") return ok(snapshot)
      if (url === "/api/databases") return ok(connections)
      const put = /^\/api\/databases\/([^/]+)$/.exec(url)
      if (put && init?.method === "PUT") {
        // The Databases endpoint merges the sent flags into the stored row.
        const index = connections.findIndex((row) => row.id === put[1])
        const body = JSON.parse(String(init.body)) as Record<string, boolean>
        connections[index] = { ...connections[index], ...body }
        return ok(connections[index])
      }
      if (url === "/api/db-approvals/req-set/approve") return ok({ ...setRequest, status: "approved" })
      if (url === "/api/db-approvals/req-del/deny") return ok({ ...deleteRequest, status: "denied" })
      if (url.startsWith("/api/db-approvals/grants/"))
        return ok({
          connectionId: "conn-dev",
          operations: ["redis.set"],
          expiresAt: "2026-12-08T11:00:00Z",
          createdAt: "2026-12-08T10:00:00Z",
        })
      if (url === "/api/db-approvals/settings") return ok({ waitSeconds: 50 })
      throw new Error(`unexpected fetch: ${method} ${url}`)
    }),
  )
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe("ApprovalsView", () => {
  /** Render and wait until both the queue and the connection list have answered. */
  const renderLoaded = async () => {
    render(<ApprovalsView />)
    await screen.findByRole("listitem", { name: "redis.set on Redis Dev" })
  }

  it("renders a pending Redis request with operation, key, connection, environment and reason", async () => {
    await renderLoaded()
    const card = screen.getByRole("listitem", { name: "redis.set on Redis Dev" })
    expect(within(card).getByText("redis.set")).toBeTruthy()
    expect(within(card).getByText("session:42")).toBeTruthy()
    expect(within(card).getByText("Redis Dev")).toBeTruthy()
    expect(within(card).getByText("Development")).toBeTruthy()
    expect(within(card).getByText("store the session token")).toBeTruthy()
  })

  it("marks a delete request as visually distinct", async () => {
    await renderLoaded()
    const deleteCard = screen.getByRole("listitem", { name: "redis.delete on Redis Prod" })
    const setCard = screen.getByRole("listitem", { name: "redis.set on Redis Dev" })
    // The delete card carries the danger tone and its operation badge the
    // destructive text colour; a set card has neither.
    expect(deleteCard.getAttribute("data-tone")).toBe("danger")
    expect(setCard.getAttribute("data-tone")).toBe("request")
    expect(within(deleteCard).getByText("redis.delete").className).toMatch(/text-destructive/)
    expect(within(setCard).getByText("redis.set").className).not.toMatch(/text-destructive/)
  })

  it("sends the approve and deny decisions to the client", async () => {
    await renderLoaded()
    const setCard = screen.getByRole("listitem", { name: "redis.set on Redis Dev" })
    fireEvent.click(within(setCard).getByRole("button", { name: "Approve" }))
    await waitFor(() =>
      expect(calls).toContainEqual({ url: "/api/db-approvals/req-set/approve", method: "POST" }),
    )

    const deleteCard = screen.getByRole("listitem", { name: "redis.delete on Redis Prod" })
    fireEvent.click(within(deleteCard).getByRole("button", { name: "Deny" }))
    await waitFor(() =>
      expect(calls).toContainEqual({ url: "/api/db-approvals/req-del/deny", method: "POST" }),
    )
  })

  it("offers the three Redis operations for a Redis connection", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Dev/)
    expect(screen.getByRole("checkbox", { name: "redis.set" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "redis.expire" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "redis.delete" })).toBeTruthy()
  })

  it("offers no auto-allow for a Production connection", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Prod/)
    expect(screen.queryByRole("checkbox")).toBeNull()
    expect(screen.getByText("Production connections cannot be auto-allowed.")).toBeTruthy()
  })

  it("explains a connection without mutation permission instead of offering a grant", async () => {
    await renderLoaded()

    await chooseConnection(/Redis NoWrite/)

    // Mutation permission (can the agent write at all) is a different thing
    // from a grant (skip the per-call approval), and the callout says so.
    expect(screen.getByText("This connection is read-only for agents.")).toBeTruthy()
    expect(screen.getByText(/Enable write access in/)).toBeTruthy()
    expect(screen.getByRole("link", { name: "Databases" }).getAttribute("href")).toBe("/dashboard/databases")
    expect((screen.getByLabelText("Duration") as HTMLInputElement).disabled).toBe(true)
    expect(screen.getByRole("button", { name: "Allow" }).hasAttribute("disabled")).toBe(true)
  })

  it("enables write access from the read-only callout and refreshes the grant controls", async () => {
    await renderLoaded()
    await chooseConnection(/Pg NoWrite/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    const insert = screen.getByRole("checkbox", { name: "Insert" })
    expect(insert.getAttribute("aria-checked")).toBe("false")
    expect(screen.getByRole("checkbox", { name: "Create / alter" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "Drop" }).getAttribute("aria-checked")).toBe("false")
    fireEvent.click(insert)
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(calls).toContainEqual({ url: "/api/databases/conn-sql", method: "PUT" }),
    )
    // The refreshed connection now offers a SQL operation, so the callout is
    // gone and the grant controls are usable.
    await waitFor(() => expect(screen.queryByText("This connection is read-only for agents.")).toBeNull())
    expect(screen.getByRole("checkbox", { name: "db.insert" })).toBeTruthy()
  })

  it("falls back to the raw payload text when it is not a JSON object", async () => {
    await renderLoaded()
    const card = screen.getByRole("listitem", { name: "redis.expire on Redis Dev" })
    expect(within(card).getByText("ttlSeconds=30 key=session:42")).toBeTruthy()
  })

  it("sizes the connection trigger to its name instead of clipping it", async () => {
    await renderLoaded()
    const trigger = screen.getByRole("combobox", { name: "Connection" })
    expect(trigger.className).toContain("w-auto")
    expect(trigger.className).toContain("max-w-full")

    await chooseConnection(/stg_reference@dev-app-mysql/)

    expect(screen.getByRole("combobox", { name: "Connection" }).textContent)
      .toContain("stg_reference@dev-app-mysql-very-long-connection-name")
  })

  it("offers durations with their unit, up to 6 hours", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Dev/)
    fireEvent.click(screen.getByRole("checkbox", { name: "redis.set" }))
    const trigger = screen.getByRole("combobox", { name: "Duration" })
    expect(trigger.textContent).toContain("10 minutes")

    fireEvent.click(trigger)
    await screen.findByRole("option", { name: "3 hours" })
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual([
      "10 minutes", "15 minutes", "30 minutes", "1 hour", "3 hours", "6 hours",
    ])
    const longest = screen.getByRole("option", { name: "6 hours" })
    fireEvent.pointerDown(longest, { button: 0, pointerType: "mouse" })
    fireEvent.pointerUp(longest, { button: 0, pointerType: "mouse" })
    fireEvent.click(longest)
    fireEvent.click(screen.getByRole("button", { name: "Allow" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/db-approvals/grants/conn-dev",
        body: expect.objectContaining({ minutes: 360 }),
      }),
    )
  })

  it("grants with the default 10 minutes", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Dev/)
    expect(screen.getByLabelText("Duration")).toBeTruthy()

    fireEvent.click(screen.getByRole("checkbox", { name: "redis.set" }))
    fireEvent.click(screen.getByRole("button", { name: "Allow" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/db-approvals/grants/conn-dev",
        body: expect.objectContaining({ minutes: 10 }),
      }),
    )
  })

  it("lists every grant of a connection and revokes only the clicked row", async () => {
    const granted = snapshot.grants
    snapshot.grants = [
      { connectionId: "conn-dev", operations: ["redis.set"], expiresAt: "2026-12-08T11:00:00Z", createdAt: "2026-12-08T10:00:00Z" },
      { connectionId: "conn-dev", operations: ["redis.expire"], expiresAt: "2026-12-08T12:00:00Z", createdAt: "2026-12-08T10:30:00Z" },
    ]
    try {
      await renderLoaded()
      const revokes = screen.getAllByRole("button", { name: "Revoke" })
      expect(revokes).toHaveLength(2)

      fireEvent.click(revokes[1])

      await waitFor(() =>
        expect(calls).toContainEqual({
          url: "/api/db-approvals/grants/conn-dev?createdAt=2026-12-08T10%3A30%3A00Z",
          method: "DELETE",
        }),
      )
      expect(calls.filter((call) => call.method === "DELETE")).toHaveLength(1)
    } finally {
      snapshot.grants = granted
    }
  })

  it("offers only publish for a RabbitMQ connection, never consume", async () => {
    await renderLoaded()
    await chooseConnection(/Rabbit Dev/)
    expect(screen.getByRole("checkbox", { name: "rmq.publish" })).toBeTruthy()
    expect(screen.queryByRole("checkbox", { name: "rmq.consume" })).toBeNull()
  })

  it("offers no auto-allow for a Production RabbitMQ connection", async () => {
    await renderLoaded()
    await chooseConnection(/Rabbit Prod/)
    expect(screen.queryByRole("checkbox")).toBeNull()
    expect(screen.getByText("Production connections cannot be auto-allowed.")).toBeTruthy()
  })

  it("shows vhost, target and count on RabbitMQ request cards, and marks consume destructive", async () => {
    await renderLoaded()
    const publishCard = screen.getByRole("listitem", { name: "rmq.publish on Rabbit Dev" })
    expect(within(publishCard).getByText("orders")).toBeTruthy()
    expect(within(publishCard).getByText("/")).toBeTruthy()
    expect(publishCard.getAttribute("data-tone")).toBe("request")

    const consumeCard = screen.getByRole("listitem", { name: "rmq.consume on Rabbit Dev" })
    expect(within(consumeCard).getByText("Count")).toBeTruthy()
    expect(within(consumeCard).getByText("1")).toBeTruthy()
    expect(consumeCard.getAttribute("data-tone")).toBe("danger")
  })

  it("offers Set, Expire and Delete in the write dialog for a Redis connection, and no SQL boxes", async () => {
    await renderLoaded()
    await chooseConnection(/Redis NoWrite/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("checkbox", { name: "Set" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "Expire" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "Delete" })).toBeTruthy()
    for (const label of ["Insert", "Update", "Create / alter", "Drop", "Publish", "Consume"]) {
      expect(screen.queryByRole("checkbox", { name: label })).toBeNull()
    }
  })

  it("saves the Redis Set and Expire flags through the Databases endpoint and leaves the SQL flags out", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Off/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    // Not read-only: no note, and the save never carries a readOnly key.
    expect(screen.queryByRole("note")).toBeNull()
    fireEvent.click(screen.getByRole("checkbox", { name: "Set" }))
    fireEvent.click(screen.getByRole("checkbox", { name: "Expire" }))
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/databases/conn-redis-off",
        body: { allowRedisSet: true, allowRedisExpire: true, allowRedisDelete: false },
      }),
    )
  })

  it("disables Enable writes until at least one switch is ticked", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Idle/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("button", { name: "Enable writes" }).hasAttribute("disabled")).toBe(true)
    fireEvent.click(screen.getByRole("checkbox", { name: "Delete" }))
    expect(screen.getByRole("button", { name: "Enable writes" }).hasAttribute("disabled")).toBe(false)
  })

  it("turns off Read-only on a read-only Redis connection when saving, and the callout goes away", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Sealed/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("note").textContent).toContain("Confirming also turns off Read-only for Redis Sealed")
    fireEvent.click(screen.getByRole("checkbox", { name: "Set" }))
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/databases/conn-redis-sealed",
        body: { readOnly: false, allowRedisSet: true, allowRedisExpire: false, allowRedisDelete: false },
      }),
    )
    await waitFor(() => expect(screen.queryByText("This connection is read-only for agents.")).toBeNull())
  })

  it("turns off Read-only on a read-only SQL connection when saving the insert flag", async () => {
    await renderLoaded()
    await chooseConnection(/Pg Sealed/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("note").textContent).toContain("Confirming also turns off Read-only for Pg Sealed")
    // The stored insert flag is already on, so confirming is enabled without a tick.
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/databases/conn-pg-sealed",
        body: {
          readOnly: false,
          allowAgentInsert: true,
          allowAgentUpdate: false,
          allowAgentDelete: false,
          allowAgentDdl: false,
          allowAgentDrop: false,
        },
      }),
    )
  })

  it("turns off Read-only on a read-only RabbitMQ connection when saving publish", async () => {
    await renderLoaded()
    await chooseConnection(/Rabbit Sealed/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("note").textContent).toContain("Confirming also turns off Read-only for Rabbit Sealed")
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/databases/conn-rmq-sealed",
        body: { readOnly: false, allowRabbitMqPublish: true, allowRabbitMqConsume: false },
      }),
    )
  })

  it("offers no Redis grant on a read-only Redis connection, and says it is read-only", async () => {
    await renderLoaded()
    await chooseConnection(/Redis Locked/)

    expect(screen.getByText("This connection is read-only for agents.")).toBeTruthy()
    expect(screen.queryByRole("checkbox", { name: "redis.set" })).toBeNull()
    expect(screen.queryByRole("checkbox", { name: "redis.delete" })).toBeNull()
  })

  it("grants any part of the MongoDB writes for a while, delete included", async () => {
    await renderLoaded()
    await chooseConnection(/Mongo Dev/)

    expect(screen.getByRole("checkbox", { name: "mongo.update" })).toBeTruthy()
    fireEvent.click(screen.getByRole("checkbox", { name: "mongo.insert" }))
    fireEvent.click(screen.getByRole("checkbox", { name: "mongo.delete" }))
    fireEvent.click(screen.getByRole("button", { name: "Allow" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/db-approvals/grants/conn-mongo",
        body: { minutes: 10, operations: ["mongo.insert", "mongo.delete"] },
      }),
    )
  })

  it("offers only the document writes in the MongoDB write dialog", async () => {
    await renderLoaded()
    await chooseConnection(/Mongo Off/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.getByRole("checkbox", { name: "Update" })).toBeTruthy()
    expect(screen.queryByRole("checkbox", { name: "Drop" })).toBeNull()
  })

  it("offers no write dialog for an Elasticsearch connection", async () => {
    await renderLoaded()
    await chooseConnection(/Search Dev/)

    expect(screen.getByText("Agents have no write operations on Elasticsearch connections.")).toBeTruthy()
    expect(screen.queryByRole("button", { name: "Enable write access" })).toBeNull()
    expect(screen.queryByRole("checkbox", { name: "Insert" })).toBeNull()
  })

  it("enables RabbitMQ publish and consume from the callout and saves only those flags", async () => {
    await renderLoaded()
    await chooseConnection(/Rabbit Off/)

    fireEvent.click(screen.getByRole("button", { name: "Enable write access" }))
    expect(screen.queryByRole("checkbox", { name: "Insert" })).toBeNull()
    fireEvent.click(screen.getByRole("checkbox", { name: "Publish" }))
    fireEvent.click(screen.getByRole("button", { name: "Enable writes" }))

    await waitFor(() =>
      expect(bodies).toContainEqual({
        url: "/api/databases/conn-rmq-off",
        body: { allowRabbitMqPublish: true, allowRabbitMqConsume: false },
      }),
    )
  })
})

