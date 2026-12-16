import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerSpecSource } from "./apiker-client"
import { ModuleSource } from "./ModuleSource"

const mocks = vi.hoisted(() => ({
  updateSourceUrl: vi.fn(),
  resolveSources: vi.fn(),
  setModuleSchedule: vi.fn(),
}))

vi.mock("./apiker-client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("./apiker-client")>()
  return { ...actual, apikerApi: { ...actual.apikerApi, ...mocks } }
})

const spec = (id: string, title: string, url: string, operationCount: number, overrides: Partial<ApikerSpecSource> = {}): ApikerSpecSource => ({
  id,
  moduleId: "m1",
  kind: "url",
  url,
  originalFileName: null,
  title,
  version: "v1",
  operationCount,
  sortOrder: 0,
  scheduleEnabled: false,
  intervalMinutes: null,
  nextRunAt: null,
  lastRunAt: null,
  lastStatus: "ok",
  lastError: null,
  ...overrides,
})

function renderPanel(specs: ApikerSpecSource[]) {
  render(
    <ModuleSource
      moduleId="m1"
      moduleName="M"
      specs={specs}
      onChanged={async () => {}}
      onDirtyChange={() => {}}
    />,
  )
}

describe("ModuleSource", () => {
  it("shows each source's URL inline and opens the detail editor on click", () => {
    renderPanel([
      spec("s1", "First API", "https://one.example.com/openapi.json", 226),
      spec("s2", "Second API", "https://two.example.com/openapi.json", 12),
    ])

    // The URL is readable in the row, not only in its tooltip; the detail
    // panel shows the selected source's URL too.
    const row = screen.getByText("First API").closest("li")!
    expect(row.textContent).toContain("https://one.example.com/openapi.json")
    expect(row.textContent).toContain("226 ops")
    expect(screen.getAllByText("https://one.example.com/openapi.json")).toHaveLength(2)

    fireEvent.click(screen.getByText("Second API"))
    expect(screen.getAllByText("https://two.example.com/openapi.json")).toHaveLength(2)
    expect(screen.getAllByText("https://one.example.com/openapi.json")).toHaveLength(1)
  })

  it("edits a URL inline and saves it without opening the detail", async () => {
    mocks.updateSourceUrl.mockResolvedValue(spec("s1", "First API", "https://one.example.com/v2.json", 226))
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226)])

    fireEvent.click(screen.getByTitle("Edit the URL"))
    fireEvent.change(screen.getByLabelText("URL of First API"), {
      target: { value: "https://one.example.com/v2.json" },
    })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() =>
      expect(mocks.updateSourceUrl).toHaveBeenCalledWith("s1", "https://one.example.com/v2.json"))
  })

  it("saves one schedule for all sources", async () => {
    mocks.setModuleSchedule.mockResolvedValue([])
    renderPanel([
      spec("s1", "First API", "https://one.example.com/openapi.json", 226, { scheduleEnabled: true, intervalMinutes: 90 }),
    ])

    expect(screen.getByText("Auto reimport - all sources")).toBeTruthy()
    fireEvent.change(screen.getByDisplayValue("90"), { target: { value: "120" } })
    fireEvent.click(screen.getByRole("button", { name: "Save schedule" }))

    await waitFor(() => expect(mocks.setModuleSchedule).toHaveBeenCalledWith("m1", true, 120))
  })
})
