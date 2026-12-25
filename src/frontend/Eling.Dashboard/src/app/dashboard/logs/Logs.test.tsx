import { beforeEach, describe, expect, it, vi } from "vitest"
import { fireEvent, render, screen, waitFor } from "@testing-library/react"

import { Logs } from "./Logs"

const mocks = vi.hoisted(() => ({ apiFetch: vi.fn(), useLogTail: vi.fn() }))

vi.mock("@/lib/api", async (original) => ({
  ...(await original<typeof import("@/lib/api")>()),
  apiFetch: mocks.apiFetch,
}))
vi.mock("@/hooks/use-log-tail", () => ({ useLogTail: mocks.useLogTail }))
vi.mock("@/hooks/use-backend-recovery", () => ({ useBackendRecovery: () => {} }))
vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}))
vi.mock("./LogsViewer", () => ({
  LogsViewer: (props: { lines: string[]; autoScroll: boolean; onScroll: (atBottom: boolean) => void }) => (
    <>
      <pre data-testid="lines" data-following={props.autoScroll}>{props.lines.join("\n")}</pre>
      <button onClick={() => props.onScroll(false)}>scroll up</button>
      <button onClick={() => props.onScroll(true)}>scroll down</button>
    </>
  ),
}))

const LIVE_TAIL = { status: "connected", lines: [], clear: () => {} }

function readCalls(): string[] {
  return mocks.apiFetch.mock.calls.map(([url]) => String(url)).filter((url) => url.includes("/read"))
}

describe("Logs environment filter", () => {
  beforeEach(() => {
    mocks.apiFetch.mockReset()
    mocks.useLogTail.mockReset().mockReturnValue(LIVE_TAIL)
    mocks.apiFetch.mockImplementation(async (url: string) => {
      if (!url.includes("/read")) return { files: [], format: "jsonl" }
      const lines = url.includes("environment=Production") ? ["prod line"] : ["prod line", "dev line"]
      return { file: "backend.jsonl", totalLines: 2, filteredTotal: lines.length, returned: lines.length, lines }
    })
  })

  it("reloads the shown lines and the live tail for the chosen environment while live", async () => {
    render(<Logs />)
    await screen.findByRole("button", { name: "Stop" })
    expect(screen.getByTestId("lines").textContent).toContain("dev line")
    await new Promise((resolve) => setTimeout(resolve, 20))
    // Going live by itself does not read the same history again.
    expect(readCalls()).toHaveLength(1)

    const trigger = screen.getByRole("combobox", { name: "Environment filter" })
    fireEvent.mouseDown(trigger)
    fireEvent.click(trigger)
    const option = await screen.findByRole("option", { name: "Production" })
    fireEvent.pointerMove(option)
    fireEvent.mouseMove(option)
    fireEvent.click(option)

    await waitFor(() => expect(screen.getByTestId("lines").textContent).toBe("prod line"))
    expect(readCalls().at(-1)).toContain("environment=Production")
    expect(mocks.useLogTail).toHaveBeenLastCalledWith(
      expect.objectContaining({ environment: "Production", enabled: true })
    )
  })

  it("offers a way back to the newest line only while scrolled up", async () => {
    render(<Logs />)
    await screen.findByRole("button", { name: "Stop" })
    expect(screen.queryByRole("button", { name: /Jump to latest/ })).toBeNull()

    fireEvent.click(screen.getByRole("button", { name: "scroll up" }))
    expect(screen.getByTestId("lines").dataset.following).toBe("false")
    fireEvent.click(screen.getByRole("button", { name: /Jump to latest/ }))

    expect(screen.getByTestId("lines").dataset.following).toBe("true")
    expect(screen.queryByRole("button", { name: /Jump to latest/ })).toBeNull()
  })

  it("labels every filter the same way, chosen or listed", async () => {
    render(<Logs />)
    await screen.findByRole("button", { name: "Stop" })

    const chosen = screen.getAllByRole("combobox").map((c) => c.textContent?.replace("▼", ""))
    expect(chosen).toEqual(["Backend", "Today (active)", "All levels", "All env", "Tail 500"])
  })
})
