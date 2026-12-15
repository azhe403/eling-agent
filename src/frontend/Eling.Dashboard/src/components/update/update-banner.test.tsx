import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { UpdateBanner, type UpdateInstallState, type UpdateStatusView } from "./update-banner"

const idleInstall: UpdateInstallState = {
  phase: "idle",
  percent: 0,
  message: null,
  running: false,
  result: null,
  updatedAt: "2026-12-15T00:00:00Z",
}

const availableStatus: UpdateStatusView = {
  currentVersion: "0.1.0-pre.30",
  latestVersion: "v0.1.0-pre.32",
  updateAvailable: true,
  releaseUrl: "https://example.test/pre32",
  releaseNotes: "notes",
  checkedAt: "2026-12-15T00:00:00Z",
  channel: "prerelease",
  installedVersion: "0.1.0-pre.30",
  restartRequired: false,
  installSupported: true,
  lastUpdate: null,
  install: idleInstall,
}

const runningInstall: UpdateInstallState = {
  phase: "downloading",
  percent: 40,
  message: "Downloading eling-backend-win-x64.zip…",
  running: true,
  result: null,
  updatedAt: "2026-12-15T00:00:01Z",
}

const succeededInstall: UpdateInstallState = {
  phase: "succeeded",
  percent: 100,
  message: "Eling v0.1.0-pre.32 installed.",
  running: false,
  result: {
    status: "applied",
    currentVersion: "0.1.0-pre.30",
    installedVersion: "0.1.0-pre.32",
    latestVersion: "v0.1.0-pre.32",
    updateAvailable: false,
    restartRequired: true,
    releaseUrl: "https://example.test/pre32",
    assetName: "eling-backend-win-x64.zip",
    installDirectory: "C:\\install",
    appliedAt: "2026-12-15T00:00:02Z",
    message: "Eling v0.1.0-pre.32 installed. The running process still executes 0.1.0-pre.30 until Eling restarts.",
    nextStep: "Restart the agent host (or reconnect the eling MCP server) to run the new binary.",
  },
  updatedAt: "2026-12-15T00:00:02Z",
}

const postInstallStatus: UpdateStatusView = {
  ...availableStatus,
  updateAvailable: false,
  restartRequired: true,
  installedVersion: "0.1.0-pre.32",
  lastUpdate: {
    fromVersion: "0.1.0-pre.30",
    toVersion: "v0.1.0-pre.32",
    installedVersion: "0.1.0-pre.32",
    appliedAt: "2026-12-15T00:00:02Z",
    status: "applied",
  },
  install: succeededInstall,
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

describe("UpdateBanner", () => {
  let routes: Map<string, () => unknown>

  beforeEach(() => {
    routes = new Map()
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

  it("shows the installed and latest versions when an update is available", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))

    render(<UpdateBanner pollIntervalMs={5} />)

    expect(await screen.findByText("Eling update available")).toBeTruthy()
    expect(screen.getByText("0.1.0-pre.30")).toBeTruthy()
    expect(screen.getByText("v0.1.0-pre.32")).toBeTruthy()
    expect(screen.getByRole("button", { name: "Install the Eling update" })).toBeTruthy()
  })

  it("renders nothing when Eling is up to date", async () => {
    routes.set("GET /api/update/status", () =>
      envelope({
        ...availableStatus,
        updateAvailable: false,
        latestVersion: "v0.1.0-pre.30",
      })
    )

    render(<UpdateBanner pollIntervalMs={5} />)

    await waitFor(() => expect(screen.queryByText(/Eling update/)).toBeNull())
  })

  it("confirms before installing, then follows the run to its result", async () => {
    let statusCalls = 0
    routes.set("GET /api/update/status", () =>
      envelope(statusCalls++ === 0 ? availableStatus : postInstallStatus)
    )
    routes.set("POST /api/update/install", () => envelope(runningInstall))
    routes.set("GET /api/update/install-status", () => envelope(succeededInstall))

    render(<UpdateBanner pollIntervalMs={5} />)

    fireEvent.click(await screen.findByRole("button", { name: "Install the Eling update" }))
    expect(await screen.findByText(/Install Eling v0.1.0-pre.32\?/)).toBeTruthy()

    fireEvent.click(screen.getByRole("button", { name: "Install update" }))

    await waitFor(() =>
      expect(fetch).toHaveBeenCalledWith(
        "/api/update/install",
        expect.objectContaining({ method: "POST" })
      )
    )
    expect(await screen.findByText(/Eling v0.1.0-pre.32 installed/)).toBeTruthy()
    expect(screen.getByText(/Restart the agent host/i)).toBeTruthy()
  })

  it("surfaces an install error instead of pretending it worked", async () => {
    routes.set("GET /api/update/status", () => envelope(availableStatus))
    routes.set("POST /api/update/install", () =>
      failure(500, "internal_error", "not enough free disk space")
    )

    render(<UpdateBanner pollIntervalMs={5} />)

    fireEvent.click(await screen.findByRole("button", { name: "Install the Eling update" }))
    fireEvent.click(await screen.findByRole("button", { name: "Install update" }))

    expect(await screen.findByText("not enough free disk space")).toBeTruthy()
  })
})
