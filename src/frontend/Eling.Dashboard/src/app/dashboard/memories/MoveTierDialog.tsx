"use client"

import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import type { Memory } from "@/lib/types"

type Props = {
  memory: Memory
  busy: boolean
  /** The server's refusal, shown inside the dialog. */
  failure: string | null
  onCancel: () => void
  onConfirm: () => void
}

/** Confirms switching a memory between Shared and Local. It stays in its workspace. */
export function MoveTierDialog({ memory, busy, failure, onCancel, onConfirm }: Props) {
  const toShared = memory.scope === "project-local"
  const name = memory.project?.id

  return (
    <AlertDialog open onOpenChange={(open) => !open && !busy && onCancel()}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{toShared ? "Make this memory Shared?" : "Make this memory Local?"}</AlertDialogTitle>
          <AlertDialogDescription>
            {toShared
              ? `It moves into the .eling folder of ${name}, where it can be committed to git and seen by others.`
              : `It moves out of the .eling folder of ${name} and is kept only on this machine.`}
          </AlertDialogDescription>
        </AlertDialogHeader>

        {/* The clamp sits inside the padded box: on the box itself, the next line shows in its bottom padding. */}
        <div className="min-w-0 rounded-lg border bg-muted/40 px-3.5 py-3">
          <p className="line-clamp-4 text-[13px] leading-relaxed wrap-anywhere text-muted-foreground">
            {memory.content}
          </p>
        </div>

        {failure && (
          <p role="alert" className="text-sm text-destructive">
            {failure}
          </p>
        )}

        <AlertDialogFooter className="-mx-6 -mb-6 px-6">
          <AlertDialogCancel disabled={busy}>Cancel</AlertDialogCancel>
          <AlertDialogAction disabled={busy} onClick={onConfirm}>
            {busy ? "Moving..." : toShared ? "Make Shared" : "Make Local"}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}
