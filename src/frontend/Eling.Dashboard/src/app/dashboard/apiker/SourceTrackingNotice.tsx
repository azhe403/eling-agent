"use client"

import { useState } from "react"
import { Info } from "lucide-react"

import { Button } from "@/components/ui/button"

type Props = {
  /** Makes the request manual; rejects with a message on failure. */
  onDetach: () => Promise<void>
  /** Restores the source's definition; rejects with a message on failure. */
  onRevert: () => Promise<void>
}

/**
 * Shown over a request tracked by an OpenAPI URL source: its stored definition
 * belongs to the document, so a local change can be overwritten by the next
 * reimport. Detaching makes it manual; reverting restores the source's version.
 */
export function SourceTrackingNotice({ onDetach, onRevert }: Props) {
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
    <div
      role="note"
      className="flex flex-wrap items-center gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-700 dark:text-amber-400"
    >
      <Info className="size-3.5 shrink-0" aria-hidden="true" />
      <span className="min-w-0 flex-1">
        This request comes from the OpenAPI source - changes can be overwritten on the next reimport.
      </span>
      <Button
        type="button"
        size="sm"
        variant="outline"
        className="cursor-pointer"
        disabled={busy !== null}
        onClick={() => void run("detach", onDetach)}
      >
        {busy === "detach" ? "Detaching…" : "Detach from source"}
      </Button>
      <Button
        type="button"
        size="sm"
        variant="ghost"
        className="cursor-pointer"
        disabled={busy !== null}
        onClick={() => void run("revert", onRevert)}
      >
        {busy === "revert" ? "Reverting…" : "Revert to spec"}
      </Button>
      {failure !== null && <p role="alert" className="w-full text-destructive">{failure}</p>}
    </div>
  )
}
