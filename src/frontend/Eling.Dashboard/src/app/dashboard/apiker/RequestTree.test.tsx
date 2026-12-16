import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { ApikerRequest } from "./apiker-client"
import { RequestTree } from "./RequestTree"

const request: ApikerRequest = {
  id: "req-1",
  moduleId: "m1",
  name: "username=tester",
  source: "manual",
  steps: [{ method: "GET", pathOrUrl: "https://x/api", body: null }],
  folder: null,
}

function renderTree() {
  const onRenameRequest = vi.fn()
  render(
    <RequestTree
      moduleId="m1"
      requests={[request]}
      indent={0}
      openFolders={new Set()}
      onToggle={() => {}}
      onOpen={() => {}}
      onDeleteRequest={() => {}}
      onRenameRequest={onRenameRequest}
      presetsByRequest={{}}
      runningIds={new Set()}
      onSavePreset={() => {}}
      onOpenPreset={() => {}}
      onDeletePreset={() => {}}
      onRenamePreset={() => {}}
    />,
  )
  return { onRenameRequest }
}

describe("RequestTree rename", () => {
  it("renames a request inline from its actions menu", () => {
    const { onRenameRequest } = renderTree()

    fireEvent.click(screen.getByRole("button", { name: "Request actions" }))
    fireEvent.click(screen.getByText("Rename"))
    fireEvent.change(screen.getByLabelText("New name for username=tester"), {
      target: { value: "  custom name  " },
    })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))

    expect(onRenameRequest).toHaveBeenCalledWith(request, "custom name")
  })

  it("cancels the rename without calling it", () => {
    const { onRenameRequest } = renderTree()

    fireEvent.click(screen.getByRole("button", { name: "Request actions" }))
    fireEvent.click(screen.getByText("Rename"))
    fireEvent.change(screen.getByLabelText("New name for username=tester"), {
      target: { value: "changed" },
    })
    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(onRenameRequest).not.toHaveBeenCalled()
    expect(screen.getByText("username=tester")).toBeTruthy()
  })
})
