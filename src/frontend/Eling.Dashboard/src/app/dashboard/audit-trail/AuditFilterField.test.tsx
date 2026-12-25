import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { AuditFilterField } from "./AuditFilterField"

const options = ["codebase_status", "memory_save", "memory_search"]

const setup = (value = "") => {
  const onApply = vi.fn()
  const onOpen = vi.fn()
  const field = (current: string) => (
    <AuditFilterField label="Action filter" placeholder="action" value={current} onApply={onApply} options={options} onOpen={onOpen} />
  )
  const { rerender } = render(field(value))
  return { onApply, onOpen, input: screen.getByRole<HTMLInputElement>("combobox", { name: "Action filter" }), show: (next: string) => rerender(field(next)) }
}

const type = (input: HTMLElement, value: string) => {
  fireEvent.focus(input)
  // Without an inputType the event counts as autofill, which opens no list.
  fireEvent.input(input, { target: { value }, inputType: "insertText" })
}

describe("AuditFilterField", () => {
  it("suggests the matching names while typing, without applying the half typed one", async () => {
    const { input, onApply, onOpen } = setup()
    type(input, "memory")
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual(["memory_save", "memory_search"])
    expect(onOpen).toHaveBeenCalled()
    expect(onApply).not.toHaveBeenCalled()
  })

  it("applies a picked name", async () => {
    const { input, onApply } = setup()
    type(input, "memory")
    fireEvent.click(await screen.findByRole("option", { name: "memory_search" }))
    expect(onApply).toHaveBeenCalledExactlyOnceWith("memory_search")
  })

  it("applies typed text on Enter, also when it is not a known name", () => {
    const { input, onApply } = setup()
    type(input, " old_action ")
    fireEvent.keyDown(input, { key: "Enter" })
    expect(onApply).toHaveBeenCalledExactlyOnceWith("old_action")
  })

  it("does not apply on the Enter that ends an IME composition", () => {
    const { input, onApply } = setup()
    type(input, "memory")
    fireEvent.keyDown(input, { key: "Enter", isComposing: true })
    expect(onApply).not.toHaveBeenCalled()
  })

  it("applies clearing the field at once", () => {
    const { input, onApply } = setup("memory_save")
    type(input, "")
    expect(onApply).toHaveBeenCalledExactlyOnceWith("")
  })

  it("clears an applied filter with the x button, shown only when there is text", () => {
    const { input, onApply, show } = setup("memory_save")
    fireEvent.click(screen.getByRole("button", { name: "Clear Action filter" }))
    expect(onApply).toHaveBeenCalledExactlyOnceWith("")
    expect(input.value).toBe("")
    show("")
    expect(screen.queryByRole("button", { name: "Clear Action filter" })).toBeNull()
  })

  it("offers every name when opened on the current filter", async () => {
    const { input } = setup("memory_save")
    fireEvent.mouseDown(input)
    fireEvent.click(input)
    expect(await screen.findAllByRole("option")).toHaveLength(options.length)
  })

  it("follows a filter changed from outside", () => {
    const { input, show } = setup("memory_save")
    show("memory_search")
    expect(input.value).toBe("memory_search")
  })
})
