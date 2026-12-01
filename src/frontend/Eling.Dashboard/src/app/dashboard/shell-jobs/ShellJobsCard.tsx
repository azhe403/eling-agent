"use client"

import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react"
import { AlertCircle, Loader2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Switch } from "@/components/ui/switch"
import { utcToLocal } from "@/lib/date-utils"

import { type ShellJobLogTail, type ShellJobRecord, forgetJob, listJobs, stopJob, tailJob } from "./shell-jobs-client"

/** Status colors stay restrained: the badge is a hint, not the main event. */
const statusTone: Record<ShellJobRecord["status"], string> = {
  Running: "text-emerald-600",
  Exited: "text-muted-foreground",
  Stopped: "text-muted-foreground",
  Lost: "text-destructive",
}

export function ShellJobsCard() {
  const [jobs, setJobs] = useState<ShellJobRecord[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [tail, setTail] = useState<ShellJobLogTail | null>(null)
  const [paused, setPaused] = useState(false)
  const [pollDone, setPollDone] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  // Kept apart from `error`: a healthy list poll must not erase a log or action error.
  const [listError, setListError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const selected = jobs.find((job) => job.id === selectedId) ?? null
  // The selected job was removed elsewhere. Adjusting during render drops it
  // before its stale log can be painted.
  if (selectedId && !selected) {
    setSelectedId(null)
    setTail(null)
    setError(null)
  }
  const shownError = listError ?? error
  const [jobQuery, setJobQuery] = useState("")
  const [logQuery, setLogQuery] = useState("")
  const jobNeedle = jobQuery.trim().toLowerCase()
  const visibleJobs = jobs.filter((job) => `${job.command} ${job.pid} ${job.status}`.toLowerCase().includes(jobNeedle))
  // Not trimmed: leading or trailing spaces can be part of what is searched for.
  const logNeedle = logQuery.toLowerCase()
  const logLines = tail?.lines ?? []
  const visibleLines = logLines.filter((line) => line.toLowerCase().includes(logNeedle))
  const logRef = useRef<HTMLPreElement>(null)
  // Scrolling up turns this off and reaching the bottom turns it back on, so
  // reading older lines is not undone by the next poll.
  const [autoScroll, setAutoScroll] = useState(true)

  useLayoutEffect(() => {
    const log = logRef.current
    if (log && autoScroll) log.scrollTop = log.scrollHeight
  }, [autoScroll, tail, logQuery])

  const trackLogScroll = () => {
    const log = logRef.current
    if (log) setAutoScroll(log.scrollHeight - log.scrollTop - log.clientHeight < 24)
  }

  const refresh = useCallback(async () => {
    try {
      const rows = await listJobs()
      setJobs(rows)
      setListError(null)
    } catch (err: unknown) {
      setListError(err instanceof Error ? err.message : "Unknown error.")
    } finally {
      setLoading(false)
    }
  }, [])

  // Jobs are started and ended by other processes, and the backend only learns
  // that a process died when the list is read, so the list is polled rather than
  // pushed. The next poll is scheduled after the previous one settles, so slow
  // responses never overlap. The first call is deferred to a microtask for the
  // repo's react-hooks lint rule.
  useEffect(() => {
    let stopped = false
    let timer: number | undefined
    const poll = async () => {
      await refresh()
      if (!stopped) timer = window.setTimeout(() => void poll(), 2_000)
    }
    void Promise.resolve().then(poll)
    return () => {
      stopped = true
      window.clearTimeout(timer)
    }
  }, [refresh])

  // Keep one timer while a job is selected and polling is not paused. A change
  // to either clears the previous timer, so two intervals can never overlap.
  const tick = useCallback(async () => {
    if (!selectedId || paused) return
    try {
      const log = await tailJob(selectedId)
      setTail(log)
      setError(null)
      if (log.status !== "Running") {
        // One final tail was just fetched; stop the interval but keep the
        // selection so Forget stays available.
        setPollDone(true)
        await refresh()
      }
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : "Unknown error.")
    }
  }, [selectedId, paused, refresh])

  useEffect(() => {
    if (!selectedId || paused || pollDone) return
    void Promise.resolve().then(tick)
    const timer = window.setInterval(() => void tick(), 1_000)
    return () => window.clearInterval(timer)
  }, [selectedId, paused, pollDone, tick])

  const select = (job: ShellJobRecord) => {
    setAutoScroll(true)
    setSelectedId(job.id)
    setPollDone(job.status !== "Running")
    setTail(null)
    setError(null)
  }

  const stop = async () => {
    if (!selected || busy) return
    setBusy(true)
    try {
      await stopJob(selected.id)
      await refresh()
      await tick()
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : "Unknown error.")
    } finally {
      setBusy(false)
    }
  }

  const forget = async () => {
    if (!selected || busy) return
    setBusy(true)
    try {
      await forgetJob(selected.id)
      setSelectedId(null)
      setTail(null)
      await refresh()
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : "Unknown error.")
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card className="min-h-0 flex-1">
      <CardHeader>
        <CardTitle>Background shell jobs</CardTitle>
        <CardDescription>
          Jobs started with <code>shell_job_start</code> keep running detached. Select one to follow its log.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex min-h-0 flex-1 flex-col gap-4">
        {loading ? (
          <p className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="size-4 animate-spin" /> Loading jobs…
          </p>
        ) : null}
        {shownError ? (
          <p role="alert" className="flex items-start gap-2 text-sm text-destructive">
            <AlertCircle className="mt-0.5 size-4 shrink-0" />
            <span className="break-words">{shownError}</span>
          </p>
        ) : null}

        <div className="grid min-h-0 flex-1 grid-cols-1 grid-rows-[minmax(0,2fr)_minmax(0,3fr)] gap-4 lg:grid-cols-[minmax(0,340px)_minmax(0,1fr)] lg:grid-rows-[minmax(0,1fr)]">
          <div className="flex min-h-0 flex-col rounded-lg border">
            <div className="border-b bg-muted/40 p-1.5">
              <Input
                type="search"
                value={jobQuery}
                onChange={(event) => setJobQuery(event.target.value)}
                placeholder="Search command, PID, status"
                aria-label="Search jobs"
                className="h-7 text-xs md:text-xs"
              />
            </div>
            <div className="divide-y overflow-y-auto">
              {visibleJobs.map((job) => (
                <button
                  key={job.id}
                  type="button"
                  onClick={() => select(job)}
                  aria-pressed={job.id === selectedId}
                  className={`block w-full px-2.5 py-1.5 text-left transition-colors ${job.id === selectedId ? "bg-muted" : "hover:bg-muted/40"}`}
                >
                  <div className="truncate font-mono text-[11px]">{job.command}</div>
                  <div className="mt-0.5 flex items-center gap-1.5 text-[11px] text-muted-foreground">
                    <span className={statusTone[job.status]}>{job.status}</span>
                    <span className="tabular-nums">PID {job.pid || "—"}</span>
                    <span>{utcToLocal(job.startedAt) || job.startedAt}</span>
                  </div>
                </button>
              ))}
              {jobs.length === 0 && !loading ? (
                <div className="px-3 py-4 text-center text-xs text-muted-foreground">
                  No jobs yet. Start one from chat with <code>shell_job_start</code>.
                </div>
              ) : null}
              {jobs.length > 0 && visibleJobs.length === 0 ? (
                <div className="px-3 py-4 text-center text-xs text-muted-foreground">No jobs match.</div>
              ) : null}
            </div>
          </div>

          <div className="flex min-h-0 min-w-0 flex-col rounded-lg border">
            <div className="flex flex-wrap items-center gap-2 border-b bg-muted/40 px-3 py-1.5">
              <span className="min-w-0 flex-1 truncate text-xs text-muted-foreground">
                {selected ? selected.command : "Select a job to see its log"}
              </span>
              {logNeedle && tail ? (
                <span className="text-xs tabular-nums text-muted-foreground">
                  {visibleLines.length} of {logLines.length} lines
                </span>
              ) : null}
              <Input
                type="search"
                value={logQuery}
                onChange={(event) => setLogQuery(event.target.value)}
                placeholder="Search log"
                aria-label="Search log"
                disabled={!selected}
                className="h-7 w-56 text-xs md:text-xs"
              />
              <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                Auto scroll
                <Switch checked={autoScroll} onCheckedChange={setAutoScroll} aria-label="Auto scroll" />
              </label>
              <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                Pause
                <Switch checked={paused} onCheckedChange={setPaused} aria-label="Pause" />
              </label>
              <Button variant="outline" size="sm" disabled={!selected || busy || selected.status !== "Running"} onClick={() => void stop()}>
                Stop
              </Button>
              <Button variant="outline" size="sm" disabled={!selected || busy || selected.status === "Running"} onClick={() => void forget()}>
                Forget
              </Button>
            </div>
            <pre
              ref={logRef}
              onScroll={trackLogScroll}
              className="min-h-0 flex-1 overflow-auto whitespace-pre-wrap break-all p-3 font-mono text-xs"
            >
              {visibleLines.join("\n")}
            </pre>
          </div>
        </div>
      </CardContent>
    </Card>
  )
}
