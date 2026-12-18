import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { Tabs } from "@/components/ui/tabs"

import { EndpointTabList } from "./EndpointTabList"

function renderStrip(onContextMenu = vi.fn()) {
  render(
    <Tabs value="a">
      <EndpointTabList
        tabs={[{ id: "a", name: "/a", method: "GET" }, { id: "b", name: "/b", method: "POST" }]}
        activeId="a"
        runningIds={new Set()}
        onClose={() => {}}
        onContextMenu={onContextMenu}
      />
    </Tabs>,
  )
  return onContextMenu
}

describe("EndpointTabList", () => {
  it("reports a right-click with the tab it happened on, not the active one", () => {
    const onContextMenu = renderStrip()

    fireEvent.contextMenu(screen.getByRole("tab", { name: "POST /b" }))

    expect(onContextMenu).toHaveBeenCalledOnce()
    expect(onContextMenu.mock.calls[0][1]).toBe("b")
  })

  it("shows the method as its own badge beside the name", () => {
    renderStrip()

    // Two requests with the same path stay distinguishable by their badge.
    expect(screen.getByText("GET")).toBeTruthy()
    expect(screen.getByText("POST")).toBeTruthy()
    expect(screen.getByRole("tab", { name: "GET /a" })).toBeTruthy()
    expect(screen.getByRole("tab", { name: "POST /b" })).toBeTruthy()
  })
})
