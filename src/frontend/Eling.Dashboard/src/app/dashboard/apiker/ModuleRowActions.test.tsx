import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { ModuleRowActions } from "./ModuleRowActions"

const noop = () => {}

describe("ModuleRowActions", () => {
  it("offers creating a child module, importing curl and opening the settings", () => {
    const onCreateChild = vi.fn()
    const onImportCurl = vi.fn()
    const onOpenSettings = vi.fn()
    render(
      <ModuleRowActions
        moduleName="Orders"
        importFailed={false}
        onCreateChild={onCreateChild}
        onCreateEndpoint={noop}
        onImportCurl={onImportCurl}
        onOpenSettings={onOpenSettings}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: "Actions for Orders" }))
    fireEvent.click(screen.getByText("New module"))
    expect(onCreateChild).toHaveBeenCalledOnce()

    fireEvent.click(screen.getByRole("button", { name: "Actions for Orders" }))
    fireEvent.click(screen.getByText("Import curl"))
    expect(onImportCurl).toHaveBeenCalledOnce()

    fireEvent.click(screen.getByRole("button", { name: "Actions for Orders" }))
    fireEvent.click(screen.getByText("Module settings"))
    expect(onOpenSettings).toHaveBeenCalledOnce()
  })

  it("hides New module at the deepest allowed level", () => {
    render(
      <ModuleRowActions
        moduleName="Deep"
        importFailed={false}
        canCreateChild={false}
        onCreateChild={noop}
        onCreateEndpoint={noop}
        onImportCurl={noop}
        onOpenSettings={noop}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: "Actions for Deep" }))
    expect(screen.queryByText("New module")).toBeNull()
    expect(screen.getByText("Import curl")).toBeTruthy()
    expect(screen.getByText("Module settings")).toBeTruthy()
  })

  it("marks a failed import on the trigger", () => {
    render(
      <ModuleRowActions
        moduleName="Orders"
        importFailed
        onCreateChild={noop}
        onCreateEndpoint={noop}
        onImportCurl={noop}
        onOpenSettings={noop}
      />,
    )

    expect(screen.getByRole("button", { name: "Actions for Orders (last import failed)" })).toBeTruthy()
  })
})
