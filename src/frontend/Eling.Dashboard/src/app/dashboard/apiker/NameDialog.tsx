"use client"

import { useState, type ReactNode } from "react"

import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

type Props = {
  title: string
  description: ReactNode
  /** The field's starting text, selected so it can be typed over. */
  initialName: string
  /** Names already used in the same scope; a match is refused inside the dialog. */
  takenNames?: string[]
  takenMessage?: string
  busy?: boolean
  /** The server's refusal, shown inside the dialog. */
  failure?: string | null
  confirmLabel: string
  busyLabel?: string
  inputId: string
  onCancel: () => void
  onConfirm: (name: string) => void
}

/**
 * The one name dialog: a full-width field that starts selected, the blank and
 * taken checks shown inside it, Enter confirms and Escape cancels.
 */
export function NameDialog({
  title,
  description,
  initialName,
  takenNames = [],
  takenMessage = "That name is already taken",
  busy = false,
  failure = null,
  confirmLabel,
  busyLabel,
  inputId,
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
      setLocalFailure(takenMessage)
      return
    }
    setLocalFailure(null)
    onConfirm(trimmed)
  }

  const shown = localFailure ?? failure

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onCancel() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
        </DialogHeader>
        <div className="grid gap-2">
          {shown && <p role="alert" className="text-sm text-destructive">{shown}</p>}
          <Label htmlFor={inputId} className="text-xs font-normal text-muted-foreground">Name</Label>
          <Input
            id={inputId}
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
            {busy ? (busyLabel ?? "Saving") : confirmLabel}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
