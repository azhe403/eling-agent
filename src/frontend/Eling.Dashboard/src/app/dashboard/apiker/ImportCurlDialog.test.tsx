import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { ImportCurlDialog } from "./ImportCurlDialog"

// Monaco cannot run in jsdom; a plain textarea stands in for the command box.
vi.mock("./CurlCommandEditor", () => ({
  CurlCommandEditor: ({ value, onChange, label }: { value: string; onChange: (value: string) => void; label?: string }) =>
    <textarea aria-label={label ?? "curl command"} value={value} onChange={(e) => onChange(e.target.value)} />,
}))

const modules = [
  { id: "m1", name: "Orders", depth: 0, hasSpec: true },
  { id: "m2", name: "Plain", depth: 1, hasSpec: false },
]

function fill(name = "lint", command = "curl https://x/y") {
  fireEvent.change(screen.getByLabelText("Name"), { target: { value: name } })
  fireEvent.change(screen.getByLabelText("curl command"), { target: { value: command } })
}

function renderDialog(overrides: Partial<Parameters<typeof ImportCurlDialog>[0]> = {}) {
  const onImport = overrides.onImport ?? vi.fn(async () => {})
  render(
    <ImportCurlDialog
      modules={modules}
      initialModuleId={null}
      failure={null}
      onImport={onImport}
      onClose={() => {}}
      {...overrides}
    />,
  )
  return onImport
}

describe("ImportCurlDialog", () => {
  it("starts on the Playground and imports there without a warning", () => {
    const onImport = renderDialog()
    fill()

    expect(screen.getByText("Playground")).toBeTruthy()
    expect(screen.queryByRole("alert")).toBeNull()
    fireEvent.click(screen.getByRole("button", { name: "Import curl" }))
    expect(onImport).toHaveBeenCalledWith(null, null, "lint", "curl https://x/y")
  })

  it("shows the module name, not its id, when it starts on a module", () => {
    renderDialog({ initialModuleId: "m2" })

    expect(screen.getByText("Plain")).toBeTruthy()
    expect(screen.queryByText("m2")).toBeNull()
  })

  it("warns when the starting module has a spec", () => {
    renderDialog({ initialModuleId: "m1" })
    fill()

    expect(screen.getByRole("alert").textContent).toContain("linked to an OpenAPI source")
  })

  it("warns nothing for a module without a source", () => {
    renderDialog({ initialModuleId: "m2" })
    fill()

    expect(screen.queryByRole("alert")).toBeNull()
  })

  it("asks before importing into a linked module, and continues on Add anyway", () => {
    const onImport = renderDialog({ initialModuleId: "m1" })
    fill()
    fireEvent.click(screen.getByRole("button", { name: "Import with warning" }))

    expect(screen.getByText("Add a manual request to Orders?")).toBeTruthy()
    expect(onImport).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole("button", { name: "Add anyway" }))
    expect(onImport).toHaveBeenCalledWith("m1", null, "lint", "curl https://x/y")
  })

  it("carries the folder it was opened from into the import", () => {
    const onImport = renderDialog({ initialModuleId: "m2", initialFolder: "a/b" })
    fill()

    expect(screen.getByText(/Saved in folder/).textContent).toContain("a/b")
    fireEvent.click(screen.getByRole("button", { name: "Import curl" }))
    expect(onImport).toHaveBeenCalledWith("m2", "a/b", "lint", "curl https://x/y")
  })

  it("drops the folder when it is cleared", () => {
    const onImport = renderDialog({ initialModuleId: "m2", initialFolder: "a/b" })
    fill()

    fireEvent.click(screen.getByRole("button", { name: "Clear" }))
    fireEvent.click(screen.getByRole("button", { name: "Import curl" }))

    expect(onImport).toHaveBeenCalledWith("m2", null, "lint", "curl https://x/y")
  })

  it("cancels the confirmation without importing", () => {
    const onImport = renderDialog({ initialModuleId: "m1" })
    fill()
    fireEvent.click(screen.getByRole("button", { name: "Import with warning" }))
    fireEvent.click(screen.getByRole("button", { name: "Back" }))

    expect(onImport).not.toHaveBeenCalled()
  })
})
