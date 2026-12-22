"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Label } from "@/components/ui/label"

import type { ApprovalConnection } from "./approvals-client"

/** The agent write permissions the Databases form edits. */
export type WritePermissions = {
  allowAgentInsert: boolean
  allowAgentUpdate: boolean
  allowAgentDelete: boolean
  allowAgentDdl: boolean
  allowAgentDrop: boolean
}

const PERMISSIONS: Array<{ key: keyof WritePermissions; label: string }> = [
  { key: "allowAgentInsert", label: "Insert" },
  { key: "allowAgentUpdate", label: "Update" },
  { key: "allowAgentDelete", label: "Delete" },
  { key: "allowAgentDdl", label: "Create / alter" },
  { key: "allowAgentDrop", label: "Drop" },
]

type Props = {
  connection: ApprovalConnection
  busy: boolean
  failure: string | null
  onCancel: () => void
  onConfirm: (permissions: WritePermissions) => void
}

/**
 * Enables agent writes on one connection from the Approvals page: the same
 * per-operation switches the Databases form has, starting from what the
 * connection already allows, with the risk spelled out before confirming.
 */
export function EnableWriteDialog({ connection, busy, failure, onCancel, onConfirm }: Props) {
  const [permissions, setPermissions] = useState<WritePermissions>({
    allowAgentInsert: connection.allowAgentInsert ?? false,
    allowAgentUpdate: connection.allowAgentUpdate ?? false,
    allowAgentDelete: connection.allowAgentDelete ?? false,
    allowAgentDdl: connection.allowAgentDdl ?? false,
    allowAgentDrop: connection.allowAgentDrop ?? false,
  })

  const toggle = (key: keyof WritePermissions, on: boolean) =>
    setPermissions((current) => ({ ...current, [key]: on }))

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onCancel() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Enable write access for {connection.name}?</DialogTitle>
          <DialogDescription>
            Agents may then run these operations on the connection. Each call still waits for
            your approval unless you open an auto-allow grant - and with a grant the agent writes
            without you seeing the statement first.
          </DialogDescription>
        </DialogHeader>
        <div className="grid gap-2">
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          {PERMISSIONS.map(({ key, label }) => (
            <Label key={key} className="flex items-center gap-2 font-normal">
              <Checkbox
                checked={permissions[key]}
                onCheckedChange={(on) => toggle(key, Boolean(on))}
                aria-label={label}
              />
              <span className="text-sm">{label}</span>
            </Label>
          ))}
        </div>
        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onCancel} disabled={busy}>
            Cancel
          </Button>
          <Button className="cursor-pointer" onClick={() => onConfirm(permissions)} disabled={busy}>
            {busy ? "Saving" : "Enable writes"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
