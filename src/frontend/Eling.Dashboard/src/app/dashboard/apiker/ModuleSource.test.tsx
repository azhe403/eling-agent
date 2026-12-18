import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerSpecSource } from "./apiker-client"
import { ModuleSource } from "./ModuleSource"

const mocks = vi.hoisted(() => ({
  updateSourceUrl: vi.fn(),
  updateSourceName: vi.fn(),
  resolveSources: vi.fn(),
  setModuleSchedule: vi.fn(),
  reimportSourceFile: vi.fn(),
  deleteSource: vi.fn(),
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
  nameOverride: null,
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
  it("shows each source's URL inline, once, without a detail card", () => {
    renderPanel([
      spec("s1", "First API", "https://one.example.com/openapi.json", 226),
      spec("s2", "Second API", "https://two.example.com/openapi.json", 12),
    ])

    // The URL is readable in the row, not only in its tooltip.
    const row = screen.getByText("First API | v1").closest("li")!
    expect(row.textContent).toContain("https://one.example.com/openapi.json")
    expect(row.textContent).toContain("226 ops")
    expect(screen.getAllByText("https://one.example.com/openapi.json")).toHaveLength(1)
    expect(screen.queryByText("Source detail")).toBeNull()
  })

  it("shows a source's last run in its row", () => {
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226,
      { lastRunAt: "2026-12-17T10:00:00Z" })])

    expect(screen.getByText(/last run/)).toBeTruthy()
  })

  it("edits a URL inline and saves it without opening the detail", async () => {
    mocks.updateSourceUrl.mockResolvedValue(spec("s1", "First API", "https://one.example.com/v2.json", 226))
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226)])

    fireEvent.click(screen.getByTitle("Edit the URL"))
    fireEvent.change(screen.getByLabelText("URL of First API | v1"), {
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

  it("renames a source inline", async () => {
    mocks.updateSourceName.mockResolvedValue(
      spec("s1", "First API", "https://one.example.com/openapi.json", 226, { nameOverride: "Custom name" }))
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226)])

    fireEvent.click(screen.getByLabelText("Edit the name of First API | v1"))
    fireEvent.change(screen.getByLabelText("Name of First API | v1"), { target: { value: "Custom name" } })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(mocks.updateSourceName).toHaveBeenCalledWith("s1", "Custom name"))
  })

  it("clears the name override back to the generated name", async () => {
    mocks.updateSourceName.mockResolvedValue(
      spec("s1", "First API", "https://one.example.com/openapi.json", 226))
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226, { nameOverride: "Custom name" })])

    // The custom name replaces the generated one everywhere in the row.
    expect(screen.queryByText("First API | v1")).toBeNull()
    fireEvent.click(screen.getByLabelText("Edit the name of Custom name"))
    fireEvent.change(screen.getByLabelText("Name of Custom name"), { target: { value: "" } })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(mocks.updateSourceName).toHaveBeenCalledWith("s1", null))
  })

  it("keeps the name pencil beside the name, not in the right action cluster", () => {
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226)])

    const name = screen.getByText("First API | v1")
    const pencil = screen.getByLabelText("Edit the name of First API | v1")
    expect(name.parentElement).toBe(pencil.parentElement)
  })

  it("reimports a file source in place from its row", async () => {
    const fileSource = spec("s1", "Files", "", 1, { kind: "file", url: null, originalFileName: "old.json" })
    mocks.reimportSourceFile.mockResolvedValue({ spec: fileSource, error: null, removed: 0 })
    renderPanel([fileSource])
    const file = new File(["{}"], "new.json", { type: "application/json" })

    fireEvent.change(screen.getByLabelText("Reimport Files | v1"), { target: { files: [file] } })

    await waitFor(() => expect(mocks.reimportSourceFile).toHaveBeenCalledWith("s1", file, false))
  })

  it("asks before removal can be enabled, and Cancel keeps it off", async () => {
    const fileSource = spec("s1", "Files", "", 1, { kind: "file", url: null, originalFileName: "old.json" })
    mocks.reimportSourceFile.mockResolvedValue({ spec: fileSource, error: null, removed: 0 })
    renderPanel([fileSource])

    fireEvent.click(screen.getByRole("switch", { name: "Remove requests no longer in the spec" }))
    expect(screen.getByText("Remove requests no longer in the spec?")).toBeTruthy()
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    const file = new File(["{}"], "new.json", { type: "application/json" })
    fireEvent.change(screen.getByLabelText("Reimport Files | v1"), { target: { files: [file] } })
    await waitFor(() => expect(mocks.reimportSourceFile).toHaveBeenCalledWith("s1", file, false))
  })

  it("reimports with removal after confirming, and reports how many were removed", async () => {
    const fileSource = spec("s1", "Files", "", 1, { kind: "file", url: null, originalFileName: "old.json" })
    mocks.reimportSourceFile.mockResolvedValue({ spec: fileSource, error: null, removed: 2 })
    renderPanel([fileSource])

    fireEvent.click(screen.getByRole("switch", { name: "Remove requests no longer in the spec" }))
    fireEvent.click(screen.getByRole("button", { name: "Enable removal" }))
    const file = new File(["{}"], "new.json", { type: "application/json" })
    fireEvent.change(screen.getByLabelText("Reimport Files | v1"), { target: { files: [file] } })

    await waitFor(() => expect(mocks.reimportSourceFile).toHaveBeenCalledWith("s1", file, true))
    expect(await screen.findByText("2 requests no longer in the spec were removed.")).toBeTruthy()
  })

  it("offers a picker instead of a by-hand message when a source has neither URL nor file", () => {
    renderPanel([spec("s1", "Empty", "", 0, { kind: "file", url: null, originalFileName: null })])

    expect(screen.getByText(/neither a URL nor a file/)).toBeTruthy()
    expect(screen.queryByText(/reimport it by hand/)).toBeNull()
    expect(screen.getByLabelText("Choose a file for Empty | v1")).toBeTruthy()
  })

  it("deletes a source after the confirmation", async () => {
    mocks.deleteSource.mockResolvedValue({ deleted: "s1" })
    renderPanel([spec("s1", "First API", "https://one.example.com/openapi.json", 226)])

    fireEvent.click(screen.getByRole("button", { name: "Delete First API | v1" }))
    expect(screen.getByText("Delete source First API | v1?")).toBeTruthy()
    fireEvent.click(screen.getByRole("button", { name: "Delete" }))

    await waitFor(() => expect(mocks.deleteSource).toHaveBeenCalledWith("s1"))
  })
})
