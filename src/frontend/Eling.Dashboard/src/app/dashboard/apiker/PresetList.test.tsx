import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerPreset } from "./apiker-client"
import { PresetList } from "./PresetList"

const preset: ApikerPreset = {
  id: "p1",
  requestId: "r1",
  name: "prod",
  inputs: "{}",
  createdAt: "2026-12-01T00:00:00Z",
  updatedAt: "2026-12-01T00:00:00Z",
}

function renderList() {
  const onRename = vi.fn()
  const onDuplicate = vi.fn()
  const onDelete = vi.fn()
  render(
    <PresetList
      presets={[preset]}
      indent={0}
      runningIds={new Set()}
      onOpen={() => {}}
      onDelete={onDelete}
      onRename={onRename}
      onDuplicate={onDuplicate}
    />,
  )
  return { onRename, onDuplicate, onDelete }
}

const openMenu = () => fireEvent.click(screen.getByRole("button", { name: "Preset actions" }))

describe("PresetList actions", () => {
  it("keeps one kebab instead of a row of inline icons, always visible", () => {
    renderList()

    const kebab = screen.getByRole("button", { name: "Preset actions" })
    expect(kebab.className).not.toContain("opacity-0")
    expect(screen.queryByLabelText("Rename preset prod")).toBeNull()
    expect(screen.queryByLabelText("Duplicate preset prod")).toBeNull()
    expect(screen.queryByLabelText("Delete preset prod")).toBeNull()
  })

  it("opens the rename dialog from the menu", () => {
    const { onRename } = renderList()

    openMenu()
    fireEvent.click(screen.getByText("Rename"))

    expect(onRename).toHaveBeenCalledWith(preset)
  })

  it("opens the duplicate dialog from the menu", () => {
    const { onDuplicate } = renderList()

    openMenu()
    fireEvent.click(screen.getByText("Duplicate"))

    expect(onDuplicate).toHaveBeenCalledWith(preset)
  })

  it("opens the delete confirmation from the menu", () => {
    const { onDelete } = renderList()

    openMenu()
    fireEvent.click(screen.getByText("Delete"))

    expect(onDelete).toHaveBeenCalledWith(preset)
  })

  it("closes the menu on Escape without calling any action", () => {
    const { onRename, onDuplicate, onDelete } = renderList()
    openMenu()

    fireEvent.keyDown(screen.getByRole("menu"), { key: "Escape" })

    expect(screen.queryByText("Rename")).toBeNull()
    expect(onRename).not.toHaveBeenCalled()
    expect(onDuplicate).not.toHaveBeenCalled()
    expect(onDelete).not.toHaveBeenCalled()
  })
})
