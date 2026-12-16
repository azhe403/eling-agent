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
  render(
    <PresetList
      presets={[preset]}
      indent={0}
      runningIds={new Set()}
      onOpen={() => {}}
      onDelete={() => {}}
      onRename={onRename}
    />,
  )
  return { onRename }
}

describe("PresetList rename", () => {
  it("renames a preset inline", () => {
    const { onRename } = renderList()

    fireEvent.click(screen.getByLabelText("Rename preset prod"))
    fireEvent.change(screen.getByLabelText("New name for prod"), { target: { value: "production" } })
    fireEvent.click(screen.getByLabelText("Save preset name"))

    expect(onRename).toHaveBeenCalledWith(preset, "production")
  })

  it("cancels the rename without calling it", () => {
    const { onRename } = renderList()

    fireEvent.click(screen.getByLabelText("Rename preset prod"))
    fireEvent.change(screen.getByLabelText("New name for prod"), { target: { value: "x" } })
    fireEvent.click(screen.getByLabelText("Cancel preset rename"))

    expect(onRename).not.toHaveBeenCalled()
    expect(screen.getByText("prod")).toBeTruthy()
  })
})
