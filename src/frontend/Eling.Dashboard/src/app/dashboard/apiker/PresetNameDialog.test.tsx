import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { copyNameFor, PresetNameDialog } from "./PresetNameDialog"

type Overrides = {
  mode?: "duplicate" | "rename"
  initialName?: string
  takenNames?: string[]
  busy?: boolean
  failure?: string | null
}

function renderDialog(overrides: Overrides = {}) {
  const onConfirm = vi.fn()
  const onCancel = vi.fn()
  render(
    <PresetNameDialog
      mode={overrides.mode ?? "duplicate"}
      sourceName="prod"
      initialName={overrides.initialName ?? "prod (copy)"}
      takenNames={overrides.takenNames ?? ["prod", "dev"]}
      busy={overrides.busy ?? false}
      failure={overrides.failure ?? null}
      onCancel={onCancel}
      onConfirm={onConfirm}
    />,
  )
  return { onConfirm, onCancel }
}

describe("PresetNameDialog", () => {
  it("pre-fills the copy name and selects it so it can be typed over", () => {
    renderDialog()

    const input = screen.getByLabelText("Name") as HTMLInputElement
    fireEvent.focus(input)

    expect(input.value).toBe("prod (copy)")
    expect(input.selectionStart).toBe(0)
    expect(input.selectionEnd).toBe("prod (copy)".length)
  })

  it("confirms on Enter and cancels on Escape", () => {
    const { onConfirm, onCancel } = renderDialog()
    const input = screen.getByLabelText("Name")

    fireEvent.change(input, { target: { value: "prod (copy)" } })
    fireEvent.keyDown(input, { key: "Enter" })
    expect(onConfirm).toHaveBeenCalledWith("prod (copy)")

    fireEvent.keyDown(input, { key: "Escape" })
    expect(onCancel).toHaveBeenCalled()
  })

  it("refuses a blank or taken name inside the dialog", () => {
    const { onConfirm } = renderDialog()
    const input = screen.getByLabelText("Name")

    fireEvent.change(input, { target: { value: "   " } })
    fireEvent.click(screen.getByRole("button", { name: "Duplicate" }))
    expect(screen.getByRole("alert").textContent).toContain("Name is required")

    fireEvent.change(input, { target: { value: "DEV" } })
    fireEvent.click(screen.getByRole("button", { name: "Duplicate" }))
    expect(screen.getByRole("alert").textContent).toContain("already exists")
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it("shows the server failure inside the dialog", () => {
    renderDialog({ failure: "a preset with that name already exists for this request" })

    expect(screen.getByRole("alert").textContent).toContain("already exists")
  })

  it("copyNameFor skips the names already taken", () => {
    expect(copyNameFor("prod", [])).toBe("prod (copy)")
    expect(copyNameFor("prod", ["prod (copy)"])).toBe("prod (copy 2)")
    expect(copyNameFor("prod", ["PROD (COPY)", "prod (copy 2)"])).toBe("prod (copy 3)")
  })
})
