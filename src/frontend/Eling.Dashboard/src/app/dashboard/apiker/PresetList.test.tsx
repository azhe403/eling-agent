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

describe("PresetList actions", () => {
  it("opens the rename dialog instead of renaming inline", () => {
    const { onRename } = renderList()

    fireEvent.click(screen.getByLabelText("Rename preset prod"))

    expect(onRename).toHaveBeenCalledWith(preset)
    expect(screen.queryByLabelText("New name for prod")).toBeNull()
  })

  it("asks to duplicate a preset", () => {
    const { onDuplicate } = renderList()

    fireEvent.click(screen.getByLabelText("Duplicate preset prod"))

    expect(onDuplicate).toHaveBeenCalledWith(preset)
  })

  it("asks to delete a preset", () => {
    const { onDelete } = renderList()

    fireEvent.click(screen.getByLabelText("Delete preset prod"))

    expect(onDelete).toHaveBeenCalledWith(preset)
  })
})
