"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

type Props = {
  mode: "duplicate" | "rename"
  /** The preset being copied or renamed. */
  sourceName: string
  /** The name the field starts with, selected so it can be typed over. */
  initialName: string
  /** Names already used by the presets of the same request, the source excluded. */
  takenNames: string[]
  busy: boolean
  /** The server's refusal, shown inside the dialog. */
  failure: string | null
  onCancel: () => void
  onConfirm: (name: string) => void
}

/**
 * The default name for a copy: "<name> (copy)", then the next free
 * "(copy N)" - the same rule the server applies to a blank name, so the
 * pre-filled field never starts out invalid.
 */
export function copyNameFor(sourceName: string, takenNames: string[]): string {
  const used = new Set(takenNames.map((name) => name.toLowerCase()))
  let candidate = `${sourceName} (copy)`
  let suffix = 2
  while (used.has(candidate.toLowerCase())) {
    candidate = `${sourceName} (copy ${suffix++})`
  }
  return candidate
}

/**
 * The preset name dialog: duplicate and rename both ask here, with a
 * full-width name that starts selected. Enter confirms, Escape cancels, and the
 * blank/taken checks are shown inside the dialog.
 */
export function PresetNameDialog({
  mode,
  sourceName,
  initialName,
  takenNames,
  busy,
  failure,
  onCancel,
  onConfirm,
}: Props) {
  const [name, setName] = useState(initialName)
  const [localFailure, setLocalFailure] = useState<string | null>(null)

  const trimmed = name.trim()
  const taken = takenNames.some((candidate) => candidate.toLowerCase() === trimmed.toLowerCase())

  const submit = () => {
    if (!trimmed) {
      setLocalFailure("Name is required")
      return
    }
    if (taken) {
      setLocalFailure("A preset with that name already exists")
      return
    }
    setLocalFailure(null)
    onConfirm(trimmed)
  }

  const shown = localFailure ?? failure
  const title = mode === "duplicate" ? "Duplicate preset" : "Rename preset"

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onCancel() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>
            {mode === "duplicate"
              ? `A copy of ${sourceName} with the same saved inputs.`
              : "The preset keeps its saved inputs; only its name changes."}
          </DialogDescription>
        </DialogHeader>
        <div className="grid gap-2">
          {shown && <p role="alert" className="text-sm text-destructive">{shown}</p>}
          <Label htmlFor="apiker-preset-name" className="text-xs font-normal text-muted-foreground">Name</Label>
          <Input
            id="apiker-preset-name"
            autoFocus
            value={name}
            className="w-full"
            onFocus={(e) => e.currentTarget.select()}
            onChange={(e) => { setLocalFailure(null); setName(e.target.value) }}
            onKeyDown={(e) => {
              if (e.key === "Enter") { e.preventDefault(); submit() }
              if (e.key === "Escape") { e.preventDefault(); onCancel() }
            }}
          />
        </div>
        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onCancel} disabled={busy}>
            Cancel
          </Button>
          <Button className="cursor-pointer" onClick={submit} disabled={busy}>
            {busy ? "Saving" : mode === "duplicate" ? "Duplicate" : "Rename"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
