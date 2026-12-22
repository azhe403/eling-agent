import { render, screen } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { apiFetch } from "@/lib/api"

import { approvalSources } from "./approval-sources"

vi.mock("@/lib/api", () => ({ apiFetch: vi.fn() }))

const source = (id: string) => approvalSources.find((entry) => entry.id === id)!
let answers: Record<string, unknown>

beforeEach(() => {
  vi.mocked(apiFetch).mockReset()
  vi.mocked(apiFetch).mockImplementation(async (url: string) => {
    if (url in answers) return answers[url]
    throw new Error(`unexpected ${url}`)
  })
})

describe("Apiker approval source", () => {
  const pending = {
    id: "r1", moduleId: "child", method: "delete", url: "https://api.test/orders/1", body: '{"a":1}',
    requestName: "Remove order", reason: "cleanup", createdAt: "2026-12-22T10:00:00Z",
  }

  it("describes the request, names a nested module and sends the chosen window", async () => {
    answers = {
      "/api/apiker/approvals": [pending],
      "/api/apiker/auto-allow": [{ moduleId: "child", method: "POST", expiresAt: "2026-12-22T10:05:00Z" }],
      "/api/apiker/tree?sort=name&order=asc": [
        { id: "root", name: "Shop", children: [{ id: "child", name: "Orders", children: [] }] },
      ],
      "/api/apiker/approvals/r1/approve?allowMinutes=15": {},
      "/api/apiker/approvals/r1/approve": {},
      "/api/apiker/approvals/r1/deny": {},
    }
    const { items: [item], allowances } = await source("apiker").load()
    render(<>{item.details}</>)
    expect(screen.getByText(/Orders · Remove order/)).toBeTruthy()
    expect(screen.getByText('{"a":1}')).toBeTruthy()
    expect(item.isDestructive).toBe(true)
    expect(allowances[0]).toMatchObject({ name: "Orders", scope: "POST" })

    await item.approve("15")
    await item.approve("0")
    await item.deny()
    const urls = vi.mocked(apiFetch).mock.calls.map(([url]) => url)
    expect(urls.slice(-3)).toEqual([
      "/api/apiker/approvals/r1/approve?allowMinutes=15",
      "/api/apiker/approvals/r1/approve",
      "/api/apiker/approvals/r1/deny",
    ])
  })

  it("names the Playground for requests and windows outside any module", async () => {
    answers = {
      "/api/apiker/approvals": [{ ...pending, moduleId: "" }],
      "/api/apiker/auto-allow": [{ moduleId: "", method: "POST", expiresAt: "2026-12-22T10:05:00Z" }],
      "/api/apiker/tree?sort=name&order=asc": [],
    }
    const { items, allowances } = await source("apiker").load()
    render(<>{items[0].details}</>)
    expect(screen.getByText(/Playground · Remove order/)).toBeTruthy()
    expect(allowances[0].name).toBe("Playground")
  })

  it("still lists the request when the module names fail to load", async () => {
    answers = { "/api/apiker/approvals": [pending], "/api/apiker/auto-allow": [] }
    const { items } = await source("apiker").load()
    render(<>{items[0].details}</>)
    expect(screen.getByText(/Unknown module/)).toBeTruthy()
  })
})

describe("database approval source", () => {
  it("shows the connection, environment and SQL, and marks a delete", async () => {
    answers = {
      "/api/db-approvals": {
        requests: [{
          id: "d1", operation: "db.delete", connectionName: "Orders DB", environment: "Production", reason: "cleanup",
          payload: JSON.stringify({ sql: "DELETE FROM orders WHERE id = 1" }), createdAt: "2026-12-22T10:00:00Z",
        }],
        grants: [], settings: { waitSeconds: 50 },
      },
      "/api/db-approvals/d1/approve": {},
    }
    const { items: [item] } = await source("database").load()
    render(<>{item.details}</>)
    for (const text of ["Orders DB", "Production", "DELETE FROM orders WHERE id = 1"]) expect(screen.getByText(text)).toBeTruthy()
    expect(item.isDestructive).toBe(true)
    await item.approve()
    expect(vi.mocked(apiFetch).mock.calls.at(-1)?.[0]).toBe("/api/db-approvals/d1/approve")
  })

  it.each([
    ["DROP TABLE orders", JSON.stringify({ sql: "DROP TABLE orders", destructive: true }), true],
    ["CREATE TABLE extra", JSON.stringify({ sql: "CREATE TABLE extra (id int)", destructive: false }), false],
    ["an unreadable statement", "DROP TABLE ord…", true],
  ])("marks DDL that drops: %s", async (_, payload, expected) => {
    answers = {
      "/api/db-approvals": {
        requests: [{
          id: "d2", operation: "db.ddl", connectionName: "Orders DB", environment: "Development", reason: "cleanup",
          payload, createdAt: "2026-12-22T10:00:00Z",
        }],
        grants: [], settings: { waitSeconds: 50 },
      },
    }
    const { items: [item] } = await source("database").load()
    expect(item.isDestructive).toBe(expected)
  })
})
