import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import type { Memory } from "@/lib/types"

import { MemoryCard } from "./MemoryCard"
import { MoveTierDialog } from "./MoveTierDialog"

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

function renderCard(scope: string) {
  const onMoveTier = vi.fn()
  render(
    <MemoryCard
      memory={memory(scope)}
      copiedId={null}
      onCopy={vi.fn()}
      onEdit={vi.fn()}
      onDelete={vi.fn()}
      onPromote={vi.fn()}
      onCopyToProject={vi.fn()}
      onMoveTier={onMoveTier}
      onMoveWorkspace={vi.fn()}
    />,
  )
  return { onMoveTier }
}

describe("MemoryCard tier badge", () => {
  it.each([
    ["project", "Shared", "Local"],
    ["project-local", "Local", "Shared"],
  ])("shows only the current tier of a %s memory and asks to switch it", (scope, current, other) => {
    const { onMoveTier } = renderCard(scope)
    expect(screen.queryByText(new RegExp(other))).toBeNull()

    fireEvent.click(screen.getByText(new RegExp(current)))

    expect(onMoveTier).toHaveBeenCalledWith(expect.objectContaining({ scope }))
  })

  it("has no tier badge on a global memory", () => {
    renderCard("global")
    expect(screen.queryByText(/Shared|Local/)).toBeNull()
  })
})

describe("MemoryCard copy button", () => {
  it.each([
    ["global", 1],
    ["project", 0],
    ["project-local", 0],
  ])("on a %s memory appears %i times", (scope, count) => {
    renderCard(scope)
    expect(screen.queryAllByRole("button", { name: "Copy to project" })).toHaveLength(count)
  })
})

describe("MemoryCard promote button", () => {
  it.each([
    ["global", 0],
    ["project", 1],
    ["project-local", 1],
  ])("on a %s memory appears %i times", (scope, count) => {
    renderCard(scope)
    expect(screen.queryAllByRole("button", { name: "Promote to global" })).toHaveLength(count)
  })
})

describe("MoveTierDialog", () => {
  it.each([
    ["project", "Make Local", /only on this machine/],
    ["project-local", "Make Shared", /committed to git/],
  ])("explains and confirms the switch of a %s memory", (scope, action, text) => {
    const onConfirm = vi.fn()
    render(
      <MoveTierDialog memory={memory(scope)} busy={false} failure={null} onCancel={vi.fn()} onConfirm={onConfirm} />,
    )
    expect(screen.getByText(text)).toBeTruthy()
    expect(onConfirm).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole("button", { name: action }))

    expect(onConfirm).toHaveBeenCalledOnce()
  })

  it("cancels without moving and shows a refusal", () => {
    const onCancel = vi.fn()
    const onConfirm = vi.fn()
    render(
      <MoveTierDialog memory={memory("project")} busy={false} failure="Not found" onCancel={onCancel} onConfirm={onConfirm} />,
    )
    expect(screen.getByRole("alert").textContent).toBe("Not found")

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }))

    expect(onCancel).toHaveBeenCalled()
    expect(onConfirm).not.toHaveBeenCalled()
  })
})
