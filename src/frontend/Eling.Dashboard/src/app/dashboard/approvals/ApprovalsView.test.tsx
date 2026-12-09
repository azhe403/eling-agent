import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react"

import { ApprovalsView } from "./ApprovalsView"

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

const snapshot = {
  requests: [setRequest, deleteRequest, rawRequest],
  grants: [],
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
]

type Call = { url: string; method: string }
let calls: Call[] = []

beforeEach(() => {
  calls = []
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? "GET"
      calls.push({ url, method })
      const ok = (data: unknown) =>
        new Response(envelope(data), { status: 200, headers: { "Content-Type": "application/json" } })
      if (url === "/api/db-approvals") return ok(snapshot)
      if (url === "/api/databases") return ok(connections)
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
    await screen.findByRole("option", { name: /Redis Dev/ })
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
    fireEvent.change(screen.getByRole("combobox", { name: "Connection" }), { target: { value: "conn-dev" } })
    expect(screen.getByRole("checkbox", { name: "redis.set" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "redis.expire" })).toBeTruthy()
    expect(screen.getByRole("checkbox", { name: "redis.delete" })).toBeTruthy()
  })

  it("offers no auto-allow for a Production connection", async () => {
    await renderLoaded()
    fireEvent.change(screen.getByRole("combobox", { name: "Connection" }), { target: { value: "conn-prod" } })
    expect(screen.queryByRole("checkbox")).toBeNull()
    expect(screen.getByText("Production connections cannot be auto-allowed.")).toBeTruthy()
  })

  it("falls back to the raw payload text when it is not a JSON object", async () => {
    await renderLoaded()
    const card = screen.getByRole("listitem", { name: "redis.expire on Redis Dev" })
    expect(within(card).getByText("ttlSeconds=30 key=session:42")).toBeTruthy()
  })
})
