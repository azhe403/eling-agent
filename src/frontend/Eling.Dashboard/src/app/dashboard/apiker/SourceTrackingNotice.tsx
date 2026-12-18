"use client"

import { useState } from "react"
import { Ellipsis, Info } from "lucide-react"

import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

type Props = {
  /** The tab has local edits a reimport could overwrite; the warning shows only then. */
  dirty: boolean
  /** Makes the request manual; rejects with a message on failure. */
  onDetach: () => Promise<void>
  /** Restores the source's definition; rejects with a message on failure. */
  onRevert: () => Promise<void>
}

/**
 * Shown over a request tracked by an OpenAPI URL source: its stored definition
 * belongs to the document, so a local change can be overwritten by the next
 * reimport. The amber text appears only while the tab has local edits - a clean
 * request has nothing to lose yet - while detaching and reverting stay in the
 * actions menu either way.
 */
export function SourceTrackingNotice({ dirty, onDetach, onRevert }: Props) {
  const [busy, setBusy] = useState<"detach" | "revert" | null>(null)
  const [failure, setFailure] = useState<string | null>(null)

  const run = async (kind: "detach" | "revert", action: () => Promise<void>) => {
    setBusy(kind)
    setFailure(null)
    try {
      await action()
    } catch (error) {
      setFailure(error instanceof Error ? error.message : "Request failed")
    } finally {
      setBusy(null)
    }
  }

  return (
    <div className="flex flex-wrap items-center gap-2">
      {dirty && (
        <div
          role="note"
          className="flex min-w-0 flex-1 items-center gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-700 dark:text-amber-400"
        >
          <Info className="size-3.5 shrink-0" aria-hidden="true" />
          <span className="min-w-0 flex-1">
            This request comes from the OpenAPI source - changes can be overwritten on the next reimport.
          </span>
        </div>
      )}
      <DropdownMenu>
        <DropdownMenuTrigger
          render={<Button variant="ghost" size="icon-sm" />}
          className="shrink-0 cursor-pointer text-muted-foreground"
          title="Source actions"
          aria-label="Source actions"
          disabled={busy !== null}
        >
          <Ellipsis className="size-3.5" aria-hidden="true" />
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-48">
          <DropdownMenuItem
            className="cursor-pointer"
            disabled={busy !== null}
            onClick={() => void run("detach", onDetach)}
          >
            {busy === "detach" ? "Detaching…" : "Detach from source"}
          </DropdownMenuItem>
          <DropdownMenuItem
            className="cursor-pointer"
            disabled={busy !== null}
            onClick={() => void run("revert", onRevert)}
          >
            {busy === "revert" ? "Reverting…" : "Revert to spec"}
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>
      {failure !== null && <p role="alert" className="w-full text-destructive">{failure}</p>}
    </div>
  )
}
