import { render, screen } from "@testing-library/react"
import { afterEach, describe, expect, it } from "vitest"

import { selectAll } from "./selection"
import { WorkspaceSelect } from "./workspace-select"

function setWidth(width: number) {
  Object.defineProperty(window, "innerWidth", { configurable: true, value: width })
}

const props = {
  rows: [],
  selection: selectAll(),
  onSelectAll: () => {},
  onSelectOnly: () => {},
  onToggleRoots: () => {},
}

describe("WorkspaceSelect", () => {
  afterEach(() => setWidth(1024))

  it("stays hidden at desktop width when no parent owns the breakpoint", () => {
    setWidth(1400)

    const { container } = render(<WorkspaceSelect {...props} />)

    expect(container.childElementCount).toBe(0)
  })

  it("renders at desktop width when the parent owns the breakpoint", () => {
    setWidth(1400)

    render(<WorkspaceSelect {...props} forceVisible />)

    expect(screen.getByText("🌐 All workspaces")).toBeDefined()
  })
})
