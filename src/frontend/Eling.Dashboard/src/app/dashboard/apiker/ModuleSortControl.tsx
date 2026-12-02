"use client"

import { ArrowUp, ArrowDown } from "lucide-react"

import type { ModuleOrder } from "./module-sorting"

type Props = {
  order: ModuleOrder
  onOrderChange: (order: ModuleOrder) => void
}

/**
 * Sort for the module list, matching the database sidebar's segmented control.
 * Server-side and read-only: the choice is sent to `/api/apiker/tree`, which
 * reorders in memory; stored module data is never written.
 */
export function ModuleSortControl({ order, onOrderChange }: Props) {
  return (
    <div
      role="group"
      aria-label="Sort modules"
      className="flex shrink-0 flex-wrap items-center gap-1 rounded-lg border bg-muted/40 p-1"
    >
      <span className="cursor-default rounded-md border border-border/40 bg-background/40 px-2.5 py-1 text-xs font-medium text-muted-foreground">
        Name
      </span>
      <span aria-hidden className="mx-0.5 h-4 w-px bg-border" />
      <button
        type="button"
        aria-pressed={order === "desc"}
        aria-label={order === "asc" ? "Sort descending" : "Sort ascending"}
        title={order === "asc" ? "Sort descending" : "Sort ascending"}
        onClick={() => onOrderChange(order === "asc" ? "desc" : "asc")}
        className="cursor-pointer rounded-md border border-border/40 bg-background/40 px-2 py-1 text-muted-foreground hover:bg-background hover:text-foreground"
      >
        {order === "asc" ? <ArrowUp className="h-3.5 w-3.5" /> : <ArrowDown className="h-3.5 w-3.5" />}
      </button>
    </div>
  )
}
