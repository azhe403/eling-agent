import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { ModuleRowActions } from "./ModuleRowActions"

describe("ModuleRowActions", () => {
  it("offers creating a child module and opening the settings", () => {
    const onCreateChild = vi.fn()
    const onOpenSettings = vi.fn()
    render(
      <ModuleRowActions
        moduleName="Orders"
        importFailed={false}
        onCreateChild={onCreateChild}
        onOpenSettings={onOpenSettings}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: "Actions for Orders" }))
    fireEvent.click(screen.getByText("New module"))
    expect(onCreateChild).toHaveBeenCalledOnce()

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
        onCreateChild={() => {}}
        onOpenSettings={() => {}}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: "Actions for Deep" }))
    expect(screen.queryByText("New module")).toBeNull()
    expect(screen.getByText("Module settings")).toBeTruthy()
  })

  it("marks a failed import on the trigger", () => {
    render(
      <ModuleRowActions
        moduleName="Orders"
        importFailed
        onCreateChild={() => {}}
        onOpenSettings={() => {}}
      />,
    )

    expect(screen.getByRole("button", { name: "Actions for Orders (last import failed)" })).toBeTruthy()
  })
})
