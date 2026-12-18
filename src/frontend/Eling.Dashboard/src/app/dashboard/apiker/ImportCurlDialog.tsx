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
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

import { CurlCommandEditor } from "./CurlCommandEditor"
import { ParentSelect } from "./ParentSelect"

export type CurlTargetModule = {
  id: string
  name: string
  /** 0-based nesting depth, for the indented picker. */
  depth: number
  /** The module is linked to at least one spec source. */
  hasSpec: boolean
}

type Props = {
  /** Every module the command may be saved into, with its spec link. */
  modules: CurlTargetModule[]
  /** The target chosen when the dialog opened; null starts on the Playground. */
  initialModuleId: string | null
  /** The folder inside that target the request lands in; null for its root. */
  initialFolder?: string | null
  /** The last failure, from the page's shared error line. */
  failure: string | null
  /** Resolves when the import was accepted; a rejection is shown through failure. */
  onImport: (targetModuleId: string | null, folder: string | null, name: string, command: string) => Promise<void>
  onClose: () => void
}

/**
 * Imports a curl command into the Playground or into a module as a manual
 * request. A manual request in a module linked to a spec does not come from the
 * document, so that target warns and asks for confirmation first.
 */
export function ImportCurlDialog({ modules, initialModuleId, initialFolder = null, failure, onImport, onClose }: Props) {
  const [name, setName] = useState("")
  const [command, setCommand] = useState("")
  const [target, setTarget] = useState<string | null>(initialModuleId)
  // The folder belongs to the target it was opened from; choosing another
  // module clears it rather than saving into a same-named folder elsewhere.
  const [folder, setFolder] = useState<string | null>(initialFolder)
  const [confirming, setConfirming] = useState(false)
  const [localFailure, setLocalFailure] = useState<string | null>(null)

  const targetModule = target === null ? null : (modules.find((m) => m.id === target) ?? null)
  // Only a manual request that lands in a spec-linked module can drift from the source.
  const needsWarning = targetModule?.hasSpec === true

  const send = async () => {
    setConfirming(false)
    await onImport(targetModule?.id ?? null, folder, name.trim(), command.trim())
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
              Save the command to the Playground, or to a module as a manual request.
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
            <Label className="text-xs font-normal text-muted-foreground">curl command</Label>
            <CurlCommandEditor value={command} onChange={(next) => { setLocalFailure(null); setCommand(next) }} />
            <Label htmlFor="apiker-curl-target" className="text-xs font-normal text-muted-foreground">Save to</Label>
            <ParentSelect
              id="apiker-curl-target"
              options={modules.map((module) => ({ id: module.id, name: module.name, depth: module.depth }))}
              value={target}
              onChange={(moduleId) => {
                if (moduleId !== target) setFolder(null)
                setTarget(moduleId)
              }}
              rootLabel="Playground"
            />
            {folder !== null && targetModule !== null && (
              <p className="flex items-center gap-1 text-xs text-muted-foreground">
                <span>Saved in folder <span className="font-mono">{folder}</span> of {targetModule.name}.</span>
                <Button
                  type="button"
                  variant="link"
                  className="h-auto cursor-pointer p-0 text-xs"
                  onClick={() => setFolder(null)}
                >
                  Clear
                </Button>
              </p>
            )}
            {needsWarning && (
              <p
                role="alert"
                className="flex items-start gap-2 rounded-md border border-amber-500/40 bg-amber-500/10 px-3 py-2 text-xs text-amber-700 dark:text-amber-400"
              >
                <TriangleAlert className="mt-0.5 size-3.5 shrink-0" aria-hidden="true" />
                <span>
                  {targetModule.name} is linked to an OpenAPI source. A manual request is not part of
                  that document: it is inconsistent with the source, and a reimport or chain resolve
                  can overwrite or lose it.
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
            <AlertDialogTitle>Add a manual request to {targetModule?.name}?</AlertDialogTitle>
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
