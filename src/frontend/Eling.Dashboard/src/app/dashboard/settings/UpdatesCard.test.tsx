import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import type { UpdateStatusView } from "@/components/update/use-update-status"
import { UpdatesCard } from "./UpdatesCard"

const availableStatus: UpdateStatusView = {
  currentVersion: "0.1.0-pre.30",
  latestVersion: "v0.1.0-pre.32",
  updateAvailable: true,
  releaseUrl: "https://example.test/pre32",
  releaseNotes: null,
  checkedAt: "2026-12-15T00:00:00Z",
  channel: "prerelease",
  installedVersion: "0.1.0-pre.30",
  restartRequired: false,
  installSupported: true,
  lastUpdate: null,
  install: null,
}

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

describe("UpdatesCard", () => {
  let routes: Map<string, () => unknown>

  beforeEach(() => {
    routes = new Map()
    // Every request goes through this stub; an unexpected one fails the test
    // instead of reaching a real endpoint.
    vi.stubGlobal(
      "fetch",
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const key = `${(init?.method ?? "GET").toUpperCase()} ${String(input)}`
        const handler = routes.get(key)
        if (!handler) return failure(404, "not_found", `unexpected fetch ${key}`)
        return handler()
      })
    )
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("shows the installed and latest versions and offers an install", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))

    render(<UpdatesCard />)

    expect(await screen.findByText("Eling update available")).toBeTruthy()
    expect(screen.getByText("0.1.0-pre.30")).toBeTruthy()
    expect(screen.getByText("v0.1.0-pre.32")).toBeTruthy()
    expect(screen.getByRole("link", { name: "Release notes" }).getAttribute("href")).toBe(
      "https://example.test/pre32"
    )
  })

  it("says the install is up to date when nothing newer exists", async () => {
    routes.set("GET /api/update/status", () =>
      envelope({ ...availableStatus, updateAvailable: false, latestVersion: "v0.1.0-pre.30" })
    )

    render(<UpdatesCard />)

    expect(await screen.findByText("Eling is up to date")).toBeTruthy()
    const install = screen.getByRole("button", { name: /Install/ }) as HTMLButtonElement
    expect(install.disabled).toBe(true)
  })

  it("checks for updates with a POST to the check endpoint", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))
    routes.set("POST /api/update/check", () => envelope(availableStatus))

    render(<UpdatesCard />)
    fireEvent.click(await screen.findByRole("button", { name: "Check for updates" }))

    await waitFor(() =>
      expect(fetch).toHaveBeenCalledWith("/api/update/check", expect.objectContaining({ method: "POST" }))
    )
  })

  it("asks before installing and does not start the install on cancel", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))

    render(<UpdatesCard />)
    fireEvent.click(await screen.findByRole("button", { name: /Install/ }))
    expect(await screen.findByText(/Install Eling v0.1.0-pre.32\?/)).toBeTruthy()

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    await waitFor(() => expect(screen.queryByText(/Install Eling v0.1.0-pre.32\?/)).toBeNull())
    expect(fetch).not.toHaveBeenCalledWith("/api/update/install", expect.anything())
  })

  it("shows an install error instead of pretending it worked", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))
    routes.set("POST /api/update/install", () =>
      failure(500, "internal_error", "not enough free disk space")
    )

    render(<UpdatesCard />)
    fireEvent.click(await screen.findByRole("button", { name: /Install/ }))
    fireEvent.click(await screen.findByRole("button", { name: "Install update" }))

    expect(await screen.findByText("not enough free disk space")).toBeTruthy()
  })
})
