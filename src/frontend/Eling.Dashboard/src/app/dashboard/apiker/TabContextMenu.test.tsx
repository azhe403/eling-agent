import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { TabContextMenu } from "./TabContextMenu"

const menu = { x: 10, y: 20, tabId: "t2" }

function renderMenu() {
  const handlers = {
    onCloseTab: vi.fn(),
    onCloseOtherTabs: vi.fn(),
    onCloseTabsToTheRight: vi.fn(),
    onCloseAllTabs: vi.fn(),
    onClose: vi.fn(),
  }
  const view = render(<TabContextMenu menu={menu} {...handlers} />)
  return { ...handlers, view }
}

describe("TabContextMenu", () => {
  it("closes the tab it was opened on", () => {
    const { onCloseTab, onClose } = renderMenu()

    fireEvent.click(screen.getByRole("menuitem", { name: "Close" }))

    expect(onCloseTab).toHaveBeenCalledOnce()
    expect(onClose).toHaveBeenCalledOnce()
  })

  it("offers the bulk closes", () => {
    const { onCloseOtherTabs, onCloseTabsToTheRight, onCloseAllTabs } = renderMenu()

    fireEvent.click(screen.getByRole("menuitem", { name: "Close others" }))
    fireEvent.click(screen.getByRole("menuitem", { name: "Close to the right" }))
    fireEvent.click(screen.getByRole("menuitem", { name: "Close all" }))

    expect(onCloseOtherTabs).toHaveBeenCalledOnce()
    expect(onCloseTabsToTheRight).toHaveBeenCalledOnce()
    expect(onCloseAllTabs).toHaveBeenCalledOnce()
  })

  it("closes on a click outside", () => {
    const { onClose, view } = renderMenu()

    fireEvent.click(view.container.firstElementChild!)

    expect(onClose).toHaveBeenCalledOnce()
  })

  it("closes on Escape", () => {
    const { onClose } = renderMenu()

    fireEvent.keyDown(window, { key: "Escape" })

    expect(onClose).toHaveBeenCalledOnce()
  })
})
