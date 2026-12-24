"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import type { Memory } from "@/lib/types"

type Props = {
  memory: Memory
  workspaces: readonly { root: string; name: string }[]
  busy: boolean
  /** The server's refusal, shown inside the dialog. */
  failure: string | null
  onCancel: () => void
  onConfirm: (root: string) => void
}

const rootKey = (root: string) => root.replace(/[\\/]+$/, "").toLowerCase()

/** Picks the workspace a memory moves to. The memory keeps its Shared or Local tier. */
export function MoveWorkspaceDialog({
  memory,
  workspaces,
  busy,
  failure,
  onCancel,
  onConfirm,
}: Props) {
  const [filter, setFilter] = useState("")
  const [chosen, setChosen] = useState("")

  const source = memory.project ? rootKey(memory.project.root) : ""
  const needle = filter.trim().toLowerCase()
  const shown = workspaces.filter(
    (w) =>
      rootKey(w.root) !== source &&
      (w.name.toLowerCase().includes(needle) || w.root.toLowerCase().includes(needle))
  )
  // A choice the filter hides must not be what the button moves to.
  const target = shown.some((w) => w.root === chosen) ? chosen : ""

  return (
    <Dialog open onOpenChange={(open) => !open && !busy && onCancel()}>
      <DialogContent>
        <DialogHeader className="min-w-0">
          <DialogTitle>Move to another workspace</DialogTitle>
          <DialogDescription>
            From {memory.project?.id}. The memory stays{" "}
            {memory.scope === "project-local" ? "Local" : "Shared"}.
          </DialogDescription>
        </DialogHeader>

        <form
          className="flex min-w-0 flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            if (target && !busy) onConfirm(target)
          }}
        >
          <Input
            autoFocus
            aria-label="Filter workspaces"
            placeholder="Filter workspaces..."
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
          />

          <div
            role="radiogroup"
            aria-label="Target workspace"
            className="max-h-72 overflow-y-auto rounded-lg border p-1"
          >
            {shown.length === 0 && (
              <p className="p-3 text-sm text-muted-foreground">No other workspace found.</p>
            )}
            {shown.map((w) => (
              <label
                key={rootKey(w.root)}
                className="flex cursor-pointer items-start gap-2.5 rounded-md px-2.5 py-2 text-sm hover:bg-accent has-checked:bg-accent"
              >
                <input
                  type="radio"
                  name="move-workspace"
                  className="mt-1"
                  checked={target === w.root}
                  disabled={busy}
                  onChange={() => setChosen(w.root)}
                />
                <span className="min-w-0">
                  <span className="block font-medium">{w.name}</span>
                  <span className="block break-all text-xs text-muted-foreground">{w.root}</span>
                </span>
              </label>
            ))}
          </div>

          {failure && (
            <p role="alert" className="text-sm text-destructive">
              {failure}
            </p>
          )}

          <DialogFooter>
            <Button type="button" variant="outline" disabled={busy} onClick={onCancel}>
              Cancel
            </Button>
            <Button type="submit" disabled={!target || busy}>
              {busy ? "Moving..." : "Move"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
