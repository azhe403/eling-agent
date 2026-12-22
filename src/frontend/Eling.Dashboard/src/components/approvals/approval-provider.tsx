"use client"

import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react"
import { usePathname } from "next/navigation"

import { useDbApprovalStream } from "@/hooks/use-db-approval-stream"

import { ApprovalDialog, type SourcedAllowance, type SourcedItem } from "./approval-dialog"
import type { ApprovalQueue, ApprovalSource } from "./approval-source"
import { approvalSources } from "./approval-sources"

type Queues = Readonly<Record<string, ApprovalQueue>>

/** "auto" opened itself for a request and leaves with the last one; "manual" stays until closed. */
type OpenMode = "auto" | "manual" | null

type ApprovalContextValue = { queues: Queues; show: () => void }

const ApprovalContext = createContext<ApprovalContextValue>({ queues: {}, show: () => {} })

/** How much one source has waiting, and the way to open the shared dialog. */
export function useApprovalDialog(sourceId: string) {
  const { queues, show } = useContext(ApprovalContext)
  const queue = queues[sourceId]
  return { waiting: queue?.items.length ?? 0, allowances: queue?.allowances.length ?? 0, show }
}

/**
 * The dashboard-wide approval dialog. An agent gives up after about a minute,
 * so a new request opens it on whatever page the person is. Closing it means
 * "later": it only opens again for a request it has not shown yet.
 */
export function ApprovalProvider({
  children,
  sources = approvalSources,
}: {
  children: React.ReactNode
  sources?: readonly ApprovalSource[]
}) {
  const pathname = usePathname()
  const [queues, setQueues] = useState<Queues>({})
  const [mode, setMode] = useState<OpenMode>(null)
  const [failure, setFailure] = useState<string | null>(null)

  const page = useRef(pathname)
  const latest = useRef<Queues>({})
  const known = useRef(new Set<string>())
  const turns = useRef(new Map<string, number>())

  useEffect(() => {
    page.current = pathname
  }, [pathname])

  const load = useCallback(async (source: ApprovalSource) => {
    const turn = (turns.current.get(source.id) ?? 0) + 1
    turns.current.set(source.id, turn)

    let queue: ApprovalQueue
    try {
      queue = await source.load()
    } catch {
      return // The next signal reads it again.
    }
    // A slower, older answer must not bring back a request that is gone.
    if (turns.current.get(source.id) !== turn) return

    const keys = queue.items.map((item) => `${source.id}:${item.id}`)
    const hasNew = keys.some((key) => !known.current.has(key))
    for (const key of keys) known.current.add(key)

    latest.current = { ...latest.current, [source.id]: queue }
    setQueues(latest.current)

    if (hasNew && page.current !== source.page) {
      setMode((current) => current ?? "auto")
    } else if (Object.values(latest.current).every((entry) => entry.items.length === 0)) {
      setMode((current) => (current === "auto" ? null : current))
    }
  }, [])

  const loadAll = useCallback(() => {
    for (const source of sources) void load(source)
  }, [load, sources])

  // Deferred one tick so the effect body does not set state synchronously.
  useEffect(() => {
    const first = setTimeout(loadAll, 0)
    return () => clearTimeout(first)
  }, [loadAll])

  useDbApprovalStream(loadAll)

  const run = async (source: ApprovalSource, action: () => Promise<unknown>) => {
    setFailure(null)
    try {
      await action()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Could not record the answer")
      // Keeps the message on screen even when the failed request was the last one.
      setMode("manual")
    }
    await load(source)
  }

  const show = useCallback(() => {
    setFailure(null)
    setMode("manual")
  }, [])

  const items: SourcedItem[] = sources
    .flatMap((source) => (queues[source.id]?.items ?? []).map((item) => ({ source, item })))
    .sort((a, b) => a.item.createdAt.localeCompare(b.item.createdAt))
  const allowances: SourcedAllowance[] = sources
    .flatMap((source) => (queues[source.id]?.allowances ?? []).map((allowance) => ({ source, allowance })))

  const value = useMemo(() => ({ queues, show }), [queues, show])

  return (
    <ApprovalContext.Provider value={value}>
      {children}
      {mode !== null && (
        <ApprovalDialog
          items={items}
          allowances={allowances}
          failure={failure}
          onRun={run}
          onClose={() => {
            setMode(null)
            setFailure(null)
          }}
        />
      )}
    </ApprovalContext.Provider>
  )
}
