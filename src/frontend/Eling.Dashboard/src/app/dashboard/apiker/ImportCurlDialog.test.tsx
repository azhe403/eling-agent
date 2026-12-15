import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { ImportCurlDialog } from "./ImportCurlDialog"

function fill(name = "lint", command = "curl https://x/y") {
  fireEvent.change(screen.getByLabelText("Name"), { target: { value: name } })
  fireEvent.change(screen.getByLabelText("curl command"), { target: { value: command } })
}

describe("ImportCurlDialog", () => {
  it("warns only when the target module has a spec source", () => {
    const props = {
      moduleId: "m1",
      moduleName: "Orders",
      failure: null,
      onImport: async () => {},
      onClose: () => {},
    }
    const { rerender } = render(<ImportCurlDialog {...props} moduleHasSource={false} />)
    fill()
    fireEvent.click(screen.getByRole("checkbox", { name: /Add to Orders/ }))
    expect(screen.queryByRole("alert")).toBeNull()

    // The same dialog with a linked source now warns for the module target.
    rerender(<ImportCurlDialog {...props} moduleHasSource />)
    expect(screen.getByRole("alert").textContent).toContain("linked to an OpenAPI source")
  })

  it("shows no warning for the Playground target", () => {
    render(
      <ImportCurlDialog
        moduleId="m1"
        moduleName="Orders"
        moduleHasSource
        failure={null}
        onImport={async () => {}}
        onClose={() => {}}
      />,
    )
    fill()
    expect(screen.queryByRole("alert")).toBeNull()
  })

  it("asks before importing into a linked module, and continues on Add anyway", () => {
    const onImport = vi.fn(async () => {})
    render(
      <ImportCurlDialog
        moduleId="m1"
        moduleName="Orders"
        moduleHasSource
        failure={null}
        onImport={onImport}
        onClose={() => {}}
      />,
    )
    fill()
    fireEvent.click(screen.getByRole("checkbox", { name: /Add to Orders/ }))
    fireEvent.click(screen.getByRole("button", { name: "Import with warning" }))

    expect(screen.getByText("Add a manual request to Orders?")).toBeTruthy()
    expect(onImport).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole("button", { name: "Add anyway" }))
    expect(onImport).toHaveBeenCalledWith("module", "lint", "curl https://x/y")
  })

  it("cancels the confirmation without importing", () => {
    const onImport = vi.fn(async () => {})
    render(
      <ImportCurlDialog
        moduleId="m1"
        moduleName="Orders"
        moduleHasSource
        failure={null}
        onImport={onImport}
        onClose={() => {}}
      />,
    )
    fill()
    fireEvent.click(screen.getByRole("checkbox", { name: /Add to Orders/ }))
    fireEvent.click(screen.getByRole("button", { name: "Import with warning" }))
    fireEvent.click(screen.getByRole("button", { name: "Back" }))

    expect(onImport).not.toHaveBeenCalled()
  })

  it("imports into the Playground when no module is selected", () => {
    const onImport = vi.fn(async () => {})
    render(
      <ImportCurlDialog
        moduleId={null}
        moduleName={null}
        moduleHasSource={false}
        failure={null}
        onImport={onImport}
        onClose={() => {}}
      />,
    )
    fill()
    fireEvent.click(screen.getByRole("button", { name: "Import curl" }))

    expect(onImport).toHaveBeenCalledWith("playground", "lint", "curl https://x/y")
  })
})
