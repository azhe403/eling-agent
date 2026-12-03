"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

import type { ApikerApproval, ApikerAutoAllow } from "./apiker-client"
import { MethodName } from "./MethodLabel"

type Props = {
  approvals: ApikerApproval[]
  /** Modules whose non-delete requests currently pass without asking. */
  windows: ApikerAutoAllow[]
  moduleNames: Record<string, string>
  /** Resolves when the server accepted the answer. */
  onDecide: (id: string, approve: boolean, allowMinutes?: number) => Promise<void>
  onRevoke: (moduleId: string) => Promise<void>
  onClose: () => void
}

const WINDOWS = [
  { value: "0", label: "Only this request" },
  { value: "5", label: "Also allow this module for 5 min" },
  { value: "15", label: "Also allow this module for 15 min" },
  { value: "30", label: "Also allow this module for 30 min" },
  { value: "60", label: "Also allow this module for 1 h" },
] as const

function secondsAgo(iso: string) {
  return Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 1000))
}

function minutesLeft(iso: string) {
  return Math.max(1, Math.ceil((new Date(iso).getTime() - Date.now()) / 60000))
}

/** What an agent wants to send, with the choice to let it or not. */
export function ApprovalsDialog({ approvals, windows, moduleNames, onDecide, onRevoke, onClose }: Props) {
  const [busy, setBusy] = useState<string | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [chosen, setChosen] = useState<Record<string, string>>({})

  const run = async (key: string, action: () => Promise<void>) => {
    setBusy(key)
    setFailure(null)
    try {
      await action()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Could not record the answer")
    } finally {
      setBusy(null)
    }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent className="max-h-[85svh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader className="pr-8">
          <DialogTitle>Agent requests</DialogTitle>
          <DialogDescription>
            An agent is waiting to send these. It gives up after about a minute, and an answer after that has no effect.
            A delete always asks.
          </DialogDescription>
        </DialogHeader>

        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        {approvals.length === 0 && <p className="text-sm text-muted-foreground">Nothing is waiting.</p>}

        <ul className="flex flex-col gap-3">
          {approvals.map((approval) => {
            const isDelete = approval.method.toUpperCase() === "DELETE"
            const minutes = Number(chosen[approval.id] ?? "0")
            return (
              <li key={approval.id} className="flex flex-col gap-2 rounded-lg border p-3">
                <div className="flex items-center gap-2">
                  <MethodName method={approval.method} />
                  <span className="min-w-0 flex-1 font-mono text-xs wrap-anywhere">{approval.url}</span>
                </div>
                <p className="text-xs text-muted-foreground">
                  {moduleNames[approval.moduleId] ?? "Unknown module"} · {approval.requestName} · asked {secondsAgo(approval.createdAt)} s ago
                </p>
                <div>
                  <p className="text-xs text-muted-foreground">Reason given</p>
                  <p className="text-sm wrap-anywhere">{approval.reason}</p>
                </div>
                {approval.body && (
                  <pre className="max-h-40 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
                    {approval.body}
                  </pre>
                )}
                <div className="flex flex-wrap items-center justify-end gap-2">
                  {!isDelete && (
                    <Select
                      value={chosen[approval.id] ?? "0"}
                      onValueChange={(value) => setChosen((c) => ({ ...c, [approval.id]: value ?? "0" }))}
                    >
                      <SelectTrigger className="w-64 cursor-pointer" aria-label="How long to allow this module">
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        {WINDOWS.map((w) => <SelectItem key={w.value} value={w.value}>{w.label}</SelectItem>)}
                      </SelectContent>
                    </Select>
                  )}
                  <Button
                    variant="outline"
                    className="cursor-pointer"
                    disabled={busy === approval.id}
                    onClick={() => void run(approval.id, () => onDecide(approval.id, false))}
                  >
                    Deny
                  </Button>
                  <Button
                    variant={isDelete ? "destructive" : "default"}
                    className="cursor-pointer"
                    disabled={busy === approval.id}
                    onClick={() => void run(approval.id, () => onDecide(approval.id, true, minutes || undefined))}
                  >
                    Approve and send
                  </Button>
                </div>
              </li>
            )
          })}
        </ul>

        {windows.length > 0 && (
          <section className="flex flex-col gap-2">
            <h3 className="text-sm font-medium">Allowed without asking</h3>
            <ul className="flex flex-col gap-2">
              {windows.map((w) => (
                <li key={w.moduleId} className="flex items-center gap-2 rounded-lg border p-2 text-sm">
                  <span className="min-w-0 flex-1 truncate">{moduleNames[w.moduleId] ?? w.moduleId}</span>
                  <span className="text-xs text-muted-foreground tabular-nums">{minutesLeft(w.expiresAt)} min left · not for deletes</span>
                  <Button
                    variant="outline"
                    size="sm"
                    className="cursor-pointer"
                    disabled={busy === w.moduleId}
                    onClick={() => void run(w.moduleId, () => onRevoke(w.moduleId))}
                  >
                    Stop
                  </Button>
                </li>
              ))}
            </ul>
          </section>
        )}
      </DialogContent>
    </Dialog>
  )
}