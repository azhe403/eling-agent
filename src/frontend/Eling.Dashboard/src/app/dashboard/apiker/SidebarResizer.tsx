"use client"

import { useRef } from "react"

export const SIDEBAR_WIDTH = { min: 220, max: 640, initial: 280, step: 16 }

export function clampSidebarWidth(width: number) {
  return Number.isFinite(width)
    ? Math.min(SIDEBAR_WIDTH.max, Math.max(SIDEBAR_WIDTH.min, Math.round(width)))
    : SIDEBAR_WIDTH.initial
}

type Props = {
  width: number
  /** Called while dragging. */
  onResize: (width: number) => void
  /** Called once a width is settled, to be remembered. */
  onCommit: (width: number) => void
}

/** The drag handle on the sidebar's right edge, shown only in the two-column layout. */
export function SidebarResizer({ width, onResize, onCommit }: Props) {
  const drag = useRef<{ x: number; width: number; latest: number } | null>(null)

  const settle = (next: number) => {
    onResize(next)
    onCommit(next)
  }

  const end = () => {
    if (!drag.current) return
    onCommit(drag.current.latest)
    drag.current = null
  }

  return (
    <div
      role="separator"
      aria-orientation="vertical"
      aria-label="Resize the module list"
      aria-valuemin={SIDEBAR_WIDTH.min}
      aria-valuemax={SIDEBAR_WIDTH.max}
      aria-valuenow={width}
      tabIndex={0}
      title="Drag to resize, double-click to reset"
      className="group/resizer absolute inset-y-0 -right-3.5 hidden w-3 cursor-col-resize touch-none justify-center outline-none lg:flex"
      onPointerDown={(e) => {
        if (e.button !== 0) return
        e.preventDefault()
        e.currentTarget.focus()
        e.currentTarget.setPointerCapture(e.pointerId)
        drag.current = { x: e.clientX, width, latest: width }
      }}
      onPointerMove={(e) => {
        if (!drag.current) return
        drag.current.latest = clampSidebarWidth(drag.current.width + e.clientX - drag.current.x)
        onResize(drag.current.latest)
      }}
      onPointerUp={end}
      onPointerCancel={end}
      onDoubleClick={() => settle(SIDEBAR_WIDTH.initial)}
      onKeyDown={(e) => {
        const next = {
          ArrowLeft: width - SIDEBAR_WIDTH.step,
          ArrowRight: width + SIDEBAR_WIDTH.step,
          Home: SIDEBAR_WIDTH.min,
          End: SIDEBAR_WIDTH.max,
        }[e.key]
        if (next === undefined) return
        e.preventDefault()
        settle(clampSidebarWidth(next))
      }}
    >
      <span
        className="h-full w-0.5 rounded-full transition-colors group-hover/resizer:bg-border group-focus-visible/resizer:bg-ring group-active/resizer:bg-ring"
        aria-hidden="true"
      />
    </div>
  )
}
