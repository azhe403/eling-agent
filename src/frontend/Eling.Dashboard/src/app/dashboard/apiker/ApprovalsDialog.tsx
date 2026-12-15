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
import { minutesLeft, windowMethodLabel } from "./auto-allow"
import { MethodName } from "./MethodLabel"

type Props = {
  approvals: ApikerApproval[]
  /** Temporary allow windows, one per module and method. */
  windows: ApikerAutoAllow[]
  moduleNames: Record<string, string>
  /** Resolves when the server accepted the answer. */
  onDecide: (id: string, approve: boolean, allowMinutes?: number) => Promise<void>
  onRevoke: (moduleId: string, method?: string | null) => Promise<void>
  onClose: () => void
}

const WINDOWS = [
  { value: "0", label: "Only this request" },
  { value: "5", minutes: 5 },
  { value: "15", minutes: 15 },
  { value: "30", minutes: 30 },
  { value: "60", minutes: 60 },
] as const

function secondsAgo(iso: string) {
  return Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 1000))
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
            Each method has its own temporary allow window.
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
                  <Select
                    value={chosen[approval.id] ?? "0"}
                    onValueChange={(value) => setChosen((c) => ({ ...c, [approval.id]: value ?? "0" }))}
                  >
                    <SelectTrigger className="w-64 cursor-pointer" aria-label="How long to allow this method">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      {WINDOWS.map((w) => (
                        <SelectItem key={w.value} value={w.value}>
                          {"minutes" in w
                            ? `Also allow ${approval.method.toUpperCase()} for ${w.minutes === 60 ? "1 h" : `${w.minutes} min`}`
                            : w.label}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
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
                <li key={`${w.moduleId}:${w.method ?? ""}`} className="flex items-center gap-2 rounded-lg border p-2 text-sm">
                  <span className="min-w-0 flex-1 truncate">{moduleNames[w.moduleId] ?? w.moduleId}</span>
                  <span className="font-mono text-xs text-muted-foreground">{windowMethodLabel(w)}</span>
                  <span className="text-xs text-muted-foreground tabular-nums">{minutesLeft(w.expiresAt)} min left</span>
                  <Button
                    variant="outline"
                    size="sm"
                    className="cursor-pointer"
                    disabled={busy === `${w.moduleId}:${w.method ?? ""}`}
                    onClick={() => void run(`${w.moduleId}:${w.method ?? ""}`, () => onRevoke(w.moduleId, w.method))}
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