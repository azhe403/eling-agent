"use client"

import { useState } from "react"
import { TriangleAlert } from "lucide-react"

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
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

type Props = {
  /** The module selected in the sidebar; null offers the Playground only. */
  moduleId: string | null
  moduleName: string | null
  /** Whether that module is linked to at least one spec source. */
  moduleHasSource: boolean
  /** The last failure, from the page's shared error line. */
  failure: string | null
  /** Resolves when the import was accepted; a rejection is shown through failure. */
  onImport: (target: "playground" | "module", name: string, command: string) => Promise<void>
  onClose: () => void
}

/**
 * Imports a curl command either into the Playground or, when a module is
 * selected, into that module as a manual request. A manual request in a module
 * linked to a spec does not come from the document, so that target warns and
 * asks for confirmation first.
 */
export function ImportCurlDialog({ moduleId, moduleName, moduleHasSource, failure, onImport, onClose }: Props) {
  const [name, setName] = useState("")
  const [command, setCommand] = useState("")
  const [intoModule, setIntoModule] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [localFailure, setLocalFailure] = useState<string | null>(null)

  const targetModule = intoModule && moduleId !== null
  // Only a manual request that lands in a spec-linked module can drift from the source.
  const needsWarning = targetModule && moduleHasSource

  const send = async () => {
    setConfirming(false)
    await onImport(targetModule ? "module" : "playground", name.trim(), command.trim())
  }

  const submit = () => {
    if (!name.trim() || !command.trim()) {
      setLocalFailure("Enter a name and a curl command")
      return
    }
    if (needsWarning) {
      setConfirming(true)
      return
    }
    void send()
  }

  const shown = localFailure ?? failure

  return (
    <>
      <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Import curl</DialogTitle>
            <DialogDescription>
              {moduleId === null
                ? "The command is saved as a Playground entry, not in a module."
                : "Save the command to the Playground, or to the selected module as a manual request."}
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            {shown && <p role="alert" className="text-sm text-destructive">{shown}</p>}
            <Label htmlFor="apiker-curl-name" className="text-xs font-normal text-muted-foreground">Name</Label>
            <Input
              id="apiker-curl-name"
              value={name}
              onChange={(e) => { setLocalFailure(null); setName(e.target.value) }}
              placeholder="lint"
            />
            <Label htmlFor="apiker-curl-command" className="text-xs font-normal text-muted-foreground">curl command</Label>
            <Input
              id="apiker-curl-command"
              value={command}
              onChange={(e) => { setLocalFailure(null); setCommand(e.target.value) }}
              placeholder="curl -X GET https://..."
            />
            {moduleId !== null && (
              <label className="flex cursor-pointer items-center gap-2 text-sm select-none">
                <Checkbox
                  checked={intoModule}
                  onCheckedChange={(checked) => setIntoModule(Boolean(checked))}
                  aria-label={`Add to ${moduleName ?? "the module"} instead of the Playground`}
                />
                Add to {moduleName ?? "the module"} instead of the Playground
              </label>
            )}
            {needsWarning && (
              <p
                role="alert"
                className="flex items-start gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-700 dark:text-amber-400"
              >
                <TriangleAlert className="mt-0.5 size-3.5 shrink-0" aria-hidden="true" />
                <span>
                  {moduleName} is linked to an OpenAPI source. A manual request is not part of that
                  document: it is inconsistent with the source, and a reimport or chain resolve can
                  overwrite or lose it.
                </span>
              </p>
            )}
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={onClose} className="cursor-pointer">Cancel</Button>
            <Button onClick={submit} className="cursor-pointer">
              {needsWarning ? "Import with warning" : "Import curl"}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <AlertDialog open={confirming} onOpenChange={setConfirming}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Add a manual request to {moduleName}?</AlertDialogTitle>
            <AlertDialogDescription>
              The module is linked to an OpenAPI source and this request does not come from it.
              It can become inconsistent with the source and may be overwritten or lost on the
              next reimport or resolve.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer">Back</AlertDialogCancel>
            <AlertDialogAction className="cursor-pointer" onClick={() => void send()}>
              Add anyway
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </>
  )
}
