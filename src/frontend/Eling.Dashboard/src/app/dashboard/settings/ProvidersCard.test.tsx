import { fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { ProvidersCard } from "./ProvidersCard"
import type { ProviderProfile, ProviderStatus } from "./providers-model"

// Fake values only; the backend never returns a key, so none is ever in a profile.
const gateway: ProviderProfile = {
  id: "p1",
  name: "Gateway",
  kind: "api",
  enabled: true,
  baseUrl: "https://gateway.example.test/v1",
  model: "model-a",
  hasKey: true,
  programPath: null,
  modelsCached: ["model-a", "model-b"],
  isDefault: true,
  contextSizes: {},
  manualContextSizes: {},
  estimatedContextSizes: {},
  hiddenModels: [],
  modelLabels: {},
}

const claude: ProviderProfile = {
  id: "p2",
  name: "Claude",
  kind: "claude-code",
  enabled: true,
  baseUrl: null,
  model: null,
  hasKey: false,
  programPath: "/usr/bin/claude",
  modelsCached: [],
  isDefault: false,
}

const signedOut: ProviderStatus = { state: "not_signed_in", message: "Not signed in.", path: "/usr/bin/claude" }
const configured: ProviderStatus = { state: "ok", message: "Configured." }

const envelope = (data: unknown) => ({
  ok: true,
  status: 200,
  text: async () => JSON.stringify({ code: "ok", message: "ok", data }),
})

const failure = (status: number, code: string, message: string) => ({
  ok: false,
  status,
  text: async () => JSON.stringify({ code, message, data: null }),
})

type Handler = (init?: RequestInit) => unknown

describe("ProvidersCard", () => {
  let routes: Map<string, Handler>
  let requests: { key: string; body: Record<string, unknown> | null }[]

  const bodyOf = (init?: RequestInit): Record<string, unknown> | null =>
    init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null

  const sentTo = (key: string) => requests.filter((request) => request.key === key)

  beforeEach(() => {
    routes = new Map()
    requests = []
    routes.set("GET /api/agent/provider/profiles", () => envelope([gateway, claude]))
    routes.set("GET /api/agent/provider/profiles/p1/status", () => envelope(configured))
    routes.set("GET /api/agent/provider/profiles/p2/status", () => envelope(signedOut))
    routes.set("GET /api/agent/provider/claude-code/install", () => envelope({ state: "idle", message: null, output: null }))
    // Every request goes through this stub; an unexpected one fails instead of reaching a real endpoint.
    vi.stubGlobal(
      "fetch",
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const key = `${(init?.method ?? "GET").toUpperCase()} ${String(input)}`
        requests.push({ key, body: bodyOf(init) })
        const handler = routes.get(key)
        if (!handler) return failure(404, "not_found", `unexpected fetch ${key}`)
        return handler(init)
      }),
    )
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  async function openGatewayEditor() {
    const row = (await screen.findByText("Gateway")).closest("li") as HTMLElement
    fireEvent.click(within(row).getByRole("button", { name: "Edit" }))
    return row
  }

  it("lists the providers in order, and the key is never shown", async () => {
    render(<ProvidersCard />)
    expect(await screen.findByText("Gateway")).toBeTruthy()
    expect(screen.getByText("Claude")).toBeTruthy()
    expect(await screen.findByText("Set up")).toBeTruthy()
    expect(await screen.findByText("Not signed in")).toBeTruthy()

    await openGatewayEditor()
    const keyInput = screen.getByLabelText("API key") as HTMLInputElement
    expect(keyInput.type).toBe("password")
    expect(keyInput.value).toBe("")
    expect(keyInput.placeholder).toBe("Stored - leave blank to keep")
  })

  it("saves without a key field when the key is left blank, so the stored one is kept", async () => {
    routes.set("PUT /api/agent/provider/profiles/p1", () => envelope({ ...gateway, name: "Gateway two" }))
    render(<ProvidersCard />)
    await openGatewayEditor()

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "Gateway two" } })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(sentTo("PUT /api/agent/provider/profiles/p1")).toHaveLength(1))
    const body = sentTo("PUT /api/agent/provider/profiles/p1")[0].body
    expect(body).not.toHaveProperty("apiKey")
    expect(body).toMatchObject({ name: "Gateway two", baseUrl: gateway.baseUrl })
  })

  it("warns when the address changes to another server, and sends no stored key there", async () => {
    routes.set("PUT /api/agent/provider/profiles/p1", () => envelope({ ...gateway, baseUrl: "https://other.example.test/v1", hasKey: false }))
    render(<ProvidersCard />)
    await openGatewayEditor()

    fireEvent.change(screen.getByLabelText("Base URL"), { target: { value: "https://other.example.test/v1" } })
    expect(screen.getByText(/The stored key belongs to the previous address/)).toBeTruthy()
    expect(screen.getByLabelText("API key").getAttribute("placeholder")).toBe("Enter the key for this address")

    fireEvent.click(screen.getByRole("button", { name: "Save" }))
    expect(await screen.findByText("Saved. The stored key was removed because the address changed.")).toBeTruthy()
    const body = sentTo("PUT /api/agent/provider/profiles/p1")[0].body
    expect(body).not.toHaveProperty("apiKey")
    expect(body).toMatchObject({ baseUrl: "https://other.example.test/v1" })
  })

  it("tests the typed values and shows the answer", async () => {
    routes.set("POST /api/agent/provider/profiles/p1/test", () => envelope({ ok: false, message: "Provider returned 401." }))
    render(<ProvidersCard />)
    await screen.findByText("Gateway")

    fireEvent.click(within((await screen.findByText("Gateway")).closest("li") as HTMLElement).getByRole("button", { name: "Test" }))
    expect(await screen.findByText("Test failed: Provider returned 401.")).toBeTruthy()
    expect(sentTo("POST /api/agent/provider/profiles/p1/test")).toHaveLength(1)
  })

  it("loads the models of a provider into the list", async () => {
    routes.set("POST /api/agent/provider/profiles/p1/models", () =>
      envelope({ models: ["model-a", "model-b", "model-c"], contextSizes: {}, estimatedContextSizes: {} }),
    )
    render(<ProvidersCard />)
    await openGatewayEditor()

    fireEvent.click(screen.getByRole("button", { name: "Load models" }))
    expect(await screen.findByText("3 models loaded.")).toBeTruthy()
    expect(screen.getByText("model-c")).toBeTruthy()
  })

  it("asks before removing a provider, then removes it", async () => {
    routes.set("DELETE /api/agent/provider/profiles/p2", () => ({ ok: true, status: 204, text: async () => "" }))
    render(<ProvidersCard />)
    const row = (await screen.findByText("Claude")).closest("li") as HTMLElement

    fireEvent.click(within(row).getByRole("button", { name: "Remove" }))
    const dialog = await screen.findByRole("alertdialog")
    expect(within(dialog).getByText("Remove “Claude”?")).toBeTruthy()
    expect(sentTo("DELETE /api/agent/provider/profiles/p2")).toHaveLength(0)

    fireEvent.click(within(dialog).getByRole("button", { name: "Remove" }))
    await waitFor(() => expect(sentTo("DELETE /api/agent/provider/profiles/p2")).toHaveLength(1))
    expect(await screen.findByText("“Claude” was removed.")).toBeTruthy()
  })

  it("shows the sign-in command for Claude Code and no button that signs in", async () => {
    render(<ProvidersCard />)
    expect(await screen.findByText('"/usr/bin/claude" auth login')).toBeTruthy()
    expect(screen.queryByRole("button", { name: /sign in/i })).toBeNull()
    expect(screen.getByRole("button", { name: "Check again" })).toBeTruthy()
  })

  it("says so when the backend predates the provider list", async () => {
    routes.set("GET /api/agent/provider/profiles", () => failure(404, "not_found", "missing"))
    render(<ProvidersCard />)
    expect(await screen.findByText(/Update Eling on this instance to manage AI providers/)).toBeTruthy()
  })
})
