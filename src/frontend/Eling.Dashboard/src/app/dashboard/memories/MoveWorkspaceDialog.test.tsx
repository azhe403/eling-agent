import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { Memory } from "@/lib/types"

import { MemoryCard } from "./MemoryCard"
import { MoveWorkspaceDialog } from "./MoveWorkspaceDialog"

const memory = (scope: string): Memory => ({
  id: "01m00000000000000000000000",
  type: "Fact",
  status: "Active",
  content: "A fact",
  tags: [],
  createdAt: "2026-12-24T00:00:00Z",
  updatedAt: "2026-12-24T00:00:00Z",
  scope,
  project: scope === "global" ? null : { id: "orders", root: "/work/orders" },
})

const workspaces = [
  { root: "/Work/orders/", name: "orders" },
  { root: "/work/billing", name: "billing" },
  { root: "/work/drivers", name: "drivers" },
]

function renderDialog(scope = "project", failure: string | null = null) {
  const onConfirm = vi.fn()
  render(
    <MoveWorkspaceDialog
      memory={memory(scope)}
      workspaces={workspaces}
      busy={false}
      failure={failure}
      onCancel={vi.fn()}
      onConfirm={onConfirm}
    />,
  )
  return { onConfirm }
}

function renderCard(scope: string) {
  const onMoveWorkspace = vi.fn()
  render(
    <MemoryCard
      memory={memory(scope)}
      copiedId={null}
      onCopy={vi.fn()}
      onEdit={vi.fn()}
      onDelete={vi.fn()}
      onPromote={vi.fn()}
      onCopyToProject={vi.fn()}
      onMoveTier={vi.fn()}
      onMoveWorkspace={onMoveWorkspace}
    />,
  )
  return { onMoveWorkspace }
}

describe("MoveWorkspaceDialog", () => {
  it("moves to the chosen workspace only after a choice", () => {
    const { onConfirm } = renderDialog()
    const move = screen.getByRole("button", { name: "Move" }) as HTMLButtonElement
    expect(move.disabled).toBe(true)

    fireEvent.click(screen.getByRole("radio", { name: /billing/ }))
    fireEvent.click(move)

    expect(onConfirm).toHaveBeenCalledWith("/work/billing")
  })

  it("leaves out the workspace the memory is already in", () => {
    renderDialog()
    expect(screen.queryByRole("radio", { name: /orders/ })).toBeNull()
    expect(screen.getAllByRole("radio")).toHaveLength(2)
  })

  it("filters the list and drops a choice that is filtered out", () => {
    renderDialog()
    fireEvent.click(screen.getByRole("radio", { name: /billing/ }))
    fireEvent.change(screen.getByLabelText("Filter workspaces"), { target: { value: "driv" } })

    expect(screen.getAllByRole("radio")).toHaveLength(1)
    expect((screen.getByRole("button", { name: "Move" }) as HTMLButtonElement).disabled).toBe(true)
  })

  it.each([
    ["project", /stays Shared/],
    ["project-local", /stays Local/],
  ])("says that a %s memory keeps its tier", (scope, text) => {
    renderDialog(scope)
    expect(screen.getByText(text)).toBeTruthy()
  })

  it("shows why a move was refused", () => {
    renderDialog("project", "Already stored there")
    expect(screen.getByRole("alert").textContent).toBe("Already stored there")
  })
})

describe("MemoryCard workspace badge", () => {
  it.each(["project", "project-local"])("opens the move dialog for a %s memory", (scope) => {
    const { onMoveWorkspace } = renderCard(scope)
    fireEvent.click(screen.getByRole("button", { name: /Move from orders/ }))
    expect(onMoveWorkspace).toHaveBeenCalledWith(expect.objectContaining({ scope }))
  })

  it("has no move badge on a global memory", () => {
    renderCard("global")
    expect(screen.queryByRole("button", { name: /Move from/ })).toBeNull()
  })
})
