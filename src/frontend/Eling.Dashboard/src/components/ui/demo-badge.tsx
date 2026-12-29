"use client"

import { DEMO_MODE } from "@/lib/demo/demo-mode"

/** A small fixed badge on every page of the demo build; renders nothing in a normal build. */
export function DemoBadge() {
  if (!DEMO_MODE) return null
  return (
    <div
      role="status"
      title="This build shows invented sample data and sends no requests to any backend."
      className="pointer-events-none fixed bottom-3 right-3 z-50 rounded-full bg-amber-400 px-3 py-1 text-xs font-medium text-black shadow"
    >
      Demo · sample data, nothing is saved
    </div>
  )
}
