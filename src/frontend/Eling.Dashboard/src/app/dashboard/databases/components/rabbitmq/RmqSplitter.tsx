"use client"

import { useRef } from "react"

/**
 * The divider between a RabbitMQ name tree and its detail pane. The same
 * behaviour as the Connections column's splitter: drag with the pointer, step
 * with the arrow keys, double-click to reset. The width is remembered per
 * browser; the detail pane always keeps its minimum.
 */

export const RMQ_TREE_WIDTH = { min: 220, max: 560, initial: 360, step: 16, minDetail: 280 } as const
export const RMQ_TREE_WIDTH_KEY = "db.rmq.treeWidth"
/** The divider's own width in the grid, in pixels; it matches the w-1.5 class. */
export const RMQ_SPLITTER_PX = 6

export const clampRmqTreeWidth = (width: number): number =>
  Number.isFinite(width) ? Math.min(RMQ_TREE_WIDTH.max, Math.max(RMQ_TREE_WIDTH.min, Math.round(width))) : RMQ_TREE_WIDTH.initial

/** A remembered width, or null when nothing valid was stored. */
export const parseRmqTreeWidth = (raw: unknown): number | null =>
  typeof raw === "number" && Number.isFinite(raw) ? clampRmqTreeWidth(raw) : null

/** The width a key press asks for, or null when the key does not resize. */
export const keyboardRmqTreeWidth = (key: string, width: number): number | null => {
  switch (key) {
    case "ArrowLeft":
      return clampRmqTreeWidth(width - RMQ_TREE_WIDTH.step)
    case "ArrowRight":
      return clampRmqTreeWidth(width + RMQ_TREE_WIDTH.step)
    case "Home":
      return RMQ_TREE_WIDTH.min
    case "End":
      return RMQ_TREE_WIDTH.max
    default:
      return null
  }
}

/** The stored width, or null. Storage can be blocked, which then means no remembered width. */
export function readRmqTreeWidth(): number | null {
  if (typeof window === "undefined") return null
  try {
    return parseRmqTreeWidth(JSON.parse(localStorage.getItem(RMQ_TREE_WIDTH_KEY) ?? "null"))
  } catch {
    return null
  }
}

/** Stores the width, or forgets it with null. A blocked store only loses the memory, not the width on screen. */
export function writeRmqTreeWidth(width: number | null): void {
  if (typeof window === "undefined") return
  try {
    if (width === null) localStorage.removeItem(RMQ_TREE_WIDTH_KEY)
    else localStorage.setItem(RMQ_TREE_WIDTH_KEY, JSON.stringify(width))
  } catch {
    // Blocked or full storage: the width still applies for this visit.
  }
}

type Props = {
  width: number
  /** Called while dragging or stepping. */
  onResize: (width: number) => void
  /** Called once a width is settled, to be remembered. */
  onCommit: (width: number) => void
  onReset: () => void
}

export function RmqSplitter({ width, onResize, onCommit, onReset }: Props) {
  const drag = useRef<{ x: number; width: number; latest: number } | null>(null)

  const end = () => {
    if (!drag.current) return
    onCommit(drag.current.latest)
    drag.current = null
  }

  return (
    <div
      role="separator"
      aria-orientation="vertical"
      aria-label="Resize the name tree and detail"
      aria-valuemin={RMQ_TREE_WIDTH.min}
      aria-valuemax={RMQ_TREE_WIDTH.max}
      aria-valuenow={width}
      tabIndex={0}
      title="Drag to resize, double-click to reset"
      className="w-1.5 shrink-0 cursor-col-resize rounded bg-transparent hover:bg-accent focus-visible:bg-accent focus-visible:outline-none"
      onPointerDown={(e) => {
        if (e.button !== 0) return
        e.preventDefault()
        e.currentTarget.focus()
        e.currentTarget.setPointerCapture(e.pointerId)
        drag.current = { x: e.clientX, width, latest: width }
      }}
      onPointerMove={(e) => {
        if (!drag.current) return
        drag.current.latest = clampRmqTreeWidth(drag.current.width + e.clientX - drag.current.x)
        onResize(drag.current.latest)
      }}
      onPointerUp={end}
      onPointerCancel={end}
      onDoubleClick={onReset}
      onKeyDown={(e) => {
        const next = keyboardRmqTreeWidth(e.key, width)
        if (next === null) return
        e.preventDefault()
        onResize(next)
        onCommit(next)
      }}
    />
  )
}
