"use client"

import { useEffect } from "react"

/** Where the tab context menu was opened, and on which tab. */
export type TabContextMenuState = {
  x: number
  y: number
  tabId: string
}

type Props = {
  menu: TabContextMenuState
  onCloseTab: () => void
  onCloseOtherTabs: () => void
  onCloseTabsToTheRight: () => void
  onCloseAllTabs: () => void
  onClose: () => void
}

/**
 * The menu that opens when a tab in the strip is right-clicked: it acts on the
 * clicked tab, not on the active one. A click outside or Escape closes it.
 */
export function TabContextMenu({
  menu,
  onCloseTab,
  onCloseOtherTabs,
  onCloseTabsToTheRight,
  onCloseAllTabs,
  onClose,
}: Props) {
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") onClose()
    }
    window.addEventListener("keydown", onKeyDown)
    return () => window.removeEventListener("keydown", onKeyDown)
  }, [onClose])

  const item = (label: string, action: () => void) => (
    <button
      key={label}
      type="button"
      role="menuitem"
      className="block w-full cursor-pointer rounded px-2 py-1 text-left text-sm hover:bg-accent"
      onClick={() => {
        action()
        onClose()
      }}
    >
      {label}
    </button>
  )

  return (
    <div className="fixed inset-0 z-50" onClick={onClose}>
      <div
        role="menu"
        aria-label="Tab actions"
        className="absolute min-w-[160px] rounded-md border border-border bg-popover p-1 shadow-md"
        style={{ left: menu.x, top: menu.y }}
        onClick={(event) => event.stopPropagation()}
      >
        {item("Close", onCloseTab)}
        {item("Close others", onCloseOtherTabs)}
        {item("Close to the right", onCloseTabsToTheRight)}
        {item("Close all", onCloseAllTabs)}
      </div>
    </div>
  )
}
