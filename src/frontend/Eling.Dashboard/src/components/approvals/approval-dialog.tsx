"use client"

import { useEffect, useRef, useState } from "react"

import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { relativeTime } from "@/lib/date-utils"

import type { ApprovalAllowance, ApprovalItem, ApprovalSource } from "./approval-source"
import { TimeLeft } from "./time-left"

export type SourcedItem = { source: ApprovalSource; item: ApprovalItem }
export type SourcedAllowance = { source: ApprovalSource; allowance: ApprovalAllowance }

type Props = {
  items: SourcedItem[]
  allowances: SourcedAllowance[]
  failure: string | null
  /** Runs one answer and re-reads its source; never rejects. */
  onRun: (source: ApprovalSource, action: () => Promise<unknown>) => Promise<void>
  onClose: () => void
}

/** Seconds matter here: an agent waits about a minute. */
function age(createdAt: string, now: number): string {
  const seconds = Math.max(0, Math.round((now - new Date(createdAt).getTime()) / 1000))
  return seconds < 60 ? `${seconds} s ago` : relativeTime(createdAt)
}

/** What agents want to do, from every source, with the choice to let them or not. */
export function ApprovalDialog({ items, allowances, failure, onRun, onClose }: Props) {
  const popup = useRef<HTMLDivElement>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const [chosen, setChosen] = useState<Record<string, string>>({})
  const [now, setNow] = useState(() => Date.now())

  useEffect(() => {
    const tick = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(tick)
  }, [])

  const run = async (key: string, source: ApprovalSource, action: () => Promise<unknown>) => {
    setBusy(key)
    await onRun(source, action)
    setBusy(null)
  }

  return (
    // It can appear in the middle of typing or clicking elsewhere: a stray
    // click must not dismiss it, and no button may hold the focus.
    <Dialog open disablePointerDismissal onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent ref={popup} initialFocus={popup} className="max-h-[85svh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader className="pr-8">
          <DialogTitle>Agent requests</DialogTitle>
          <DialogDescription>
            An agent is waiting for your answer. It gives up after about a minute, and an answer after that has no
            effect. Close this to decide later.
          </DialogDescription>
        </DialogHeader>

        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        {items.length === 0 && <p className="text-sm text-muted-foreground">Nothing is waiting.</p>}

        {items.length > 0 && (
          <ul className="flex min-w-0 flex-col gap-3">
            {items.map(({ source, item }) => {
              const key = `${source.id}:${item.id}`
              const choice = chosen[key] ?? item.choices?.options[0]?.value
              return (
                <li key={key} aria-label={item.name} className="flex min-w-0 flex-col gap-2 rounded-lg border p-3">
                  <div className="flex items-center justify-between gap-2">
                    <Badge variant="secondary">{source.label}</Badge>
                    <span className="text-xs text-muted-foreground tabular-nums">asked {age(item.createdAt, now)}</span>
                  </div>
                  {item.details}
                  <div>
                    <p className="text-xs text-muted-foreground">Reason given</p>
                    <p className="text-sm wrap-anywhere">{item.reason}</p>
                  </div>
                  <div className="flex flex-wrap items-center justify-end gap-2">
                    {item.choices && (
                      <Select
                        items={item.choices.options}
                        value={choice}
                        onValueChange={(value) => { if (value) setChosen((c) => ({ ...c, [key]: value })) }}
                      >
                        <SelectTrigger className="w-64 cursor-pointer" aria-label={item.choices.label}>
                          <SelectValue />
                        </SelectTrigger>
                        <SelectContent>
                          {item.choices.options.map((option) => (
                            <SelectItem key={option.value} value={option.value}>{option.label}</SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                    )}
                    <Button
                      variant="outline"
                      className="cursor-pointer"
                      disabled={busy === key}
                      onClick={() => void run(key, source, item.deny)}
                    >
                      Deny
                    </Button>
                    <Button
                      variant={item.isDestructive ? "destructive" : "default"}
                      className="cursor-pointer"
                      disabled={busy === key}
                      onClick={() => void run(key, source, () => item.approve(choice))}
                    >
                      {item.approveLabel ?? "Approve"}
                    </Button>
                  </div>
                </li>
              )
            })}
          </ul>
        )}

        {allowances.length > 0 && (
          <section className="flex min-w-0 flex-col gap-2">
            <h3 className="text-sm font-medium">Allowed without asking</h3>
            <ul className="flex flex-col gap-2">
              {allowances.map(({ source, allowance }) => {
                const key = `${source.id}:allow:${allowance.id}`
                return (
                  <li key={key} className="flex items-center gap-2 rounded-lg border p-2 text-sm">
                    <Badge variant="secondary">{source.label}</Badge>
                    <span className="min-w-0 flex-1 truncate">{allowance.name}</span>
                    <span className="font-mono text-xs text-muted-foreground">{allowance.scope}</span>
                    <TimeLeft expiresAt={allowance.expiresAt} />
                    <Button
                      variant="outline"
                      size="sm"
                      className="cursor-pointer"
                      disabled={busy === key}
                      onClick={() => void run(key, source, allowance.revoke)}
                    >
                      Stop
                    </Button>
                  </li>
                )
              })}
            </ul>
          </section>
        )}
      </DialogContent>
    </Dialog>
  )
}
