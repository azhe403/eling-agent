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

/** Asks before an install replaces the binary and the dashboard on disk. */
export function UpdateInstallDialog({
  open,
  onOpenChange,
  latest,
  onConfirm,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  latest: string
  onConfirm: () => void
}) {
  return (
    <AlertDialog open={open} onOpenChange={onOpenChange}>
      <AlertDialogContent className="w-[94vw] sm:max-w-lg">
        <AlertDialogHeader>
          <AlertDialogTitle>Install Eling {latest}?</AlertDialogTitle>
          <AlertDialogDescription>
            The backend binary and the dashboard UI on disk are replaced with the verified release.
            Running processes keep the old version until they restart, so the agent host has to
            restart afterwards to run the new one.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction onClick={onConfirm}>Install update</AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}
