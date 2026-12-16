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

import type { ApikerSpecSource } from "./apiker-client"
import { effectiveSourceName } from "./source-name"

type Props = {
  /** The source to delete, or null when the dialog is closed. */
  source: ApikerSpecSource | null
  onCancel: () => void
  onDelete: (source: ApikerSpecSource) => void
}

/** Confirms deleting one source; the requests it made stay until the next resolve. */
export function DeleteSourceDialog({ source, onCancel, onDelete }: Props) {
  return (
    <AlertDialog open={source !== null} onOpenChange={(open) => { if (!open) onCancel() }}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>Delete source {source ? effectiveSourceName(source) : ""}?</AlertDialogTitle>
          <AlertDialogDescription>
            Its payload file is removed from the chain. The requests it generated stay until the next resolve.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel className="cursor-pointer">Cancel</AlertDialogCancel>
          <AlertDialogAction
            className="cursor-pointer"
            onClick={() => {
              const target = source
              onCancel()
              if (target) onDelete(target)
            }}
          >
            Delete
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}
