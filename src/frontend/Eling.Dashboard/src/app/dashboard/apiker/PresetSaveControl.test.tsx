import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { PresetSaveControl } from "./PresetSaveControl"

function renderControl({ takenNames = ["Preset 1"] }: { takenNames?: string[] } = {}) {
  const onSave = vi.fn()
  render(<PresetSaveControl onSave={onSave} onDelete={vi.fn()} takenNames={takenNames} />)
  fireEvent.click(screen.getByRole("button", { name: "Request actions" }))
  fireEvent.click(screen.getByText("Create preset"))
  return { onSave }
}

describe("PresetSaveControl create", () => {
  it("asks for the name in the dialog before creating", () => {
    const { onSave } = renderControl()

    const input = screen.getByLabelText("Name") as HTMLInputElement
    expect(input.value).toBe("Preset 2")
    fireEvent.change(input, { target: { value: "  Big page  " } })
    fireEvent.click(screen.getByRole("button", { name: "Create" }))

    expect(onSave).toHaveBeenCalledWith("Big page")
  })

  it("creates nothing on cancel", () => {
    const { onSave } = renderControl()

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(onSave).not.toHaveBeenCalled()
    expect(screen.queryByLabelText("Name")).toBeNull()
  })

  it("refuses a blank or taken name inside the dialog", () => {
    const { onSave } = renderControl({ takenNames: ["Preset 1"] })

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "   " } })
    fireEvent.click(screen.getByRole("button", { name: "Create" }))
    expect(screen.getByRole("alert").textContent).toContain("required")

    fireEvent.change(screen.getByLabelText("Name"), { target: { value: "preset 1" } })
    fireEvent.click(screen.getByRole("button", { name: "Create" }))
    expect(screen.getByRole("alert").textContent).toContain("already exists")
    expect(onSave).not.toHaveBeenCalled()
  })
})
