"use client"

import { useCallback, useEffect, useState } from "react"
import { AlertCircle, Loader2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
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
  const [busy, setBusy] = useState(false)
  const selected = jobs.find((job) => job.id === selectedId) ?? null

  const refresh = useCallback(async () => {
    try {
      const rows = await listJobs()
      setJobs(rows)
      setError(null)
      return rows
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : "Unknown error.")
      return []
    } finally {
      setLoading(false)
    }
  }, [])

  // Defer to a microtask so the async state updates never happen in the
  // synchronous body of the effect (the repo's react-hooks lint rule).
  useEffect(() => {
    void Promise.resolve().then(refresh)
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
    <Card>
      <CardHeader>
        <CardTitle>Background shell jobs</CardTitle>
        <CardDescription>
          Jobs started with <code>shell_job_start</code> keep running detached. Select one to follow its log.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {loading ? (
          <p className="flex items-center gap-2 text-sm text-muted-foreground">
            <Loader2 className="size-4 animate-spin" /> Loading jobs…
          </p>
        ) : null}
        {error ? (
          <p role="alert" className="flex items-start gap-2 text-sm text-destructive">
            <AlertCircle className="mt-0.5 size-4 shrink-0" />
            <span className="break-words">{error}</span>
          </p>
        ) : null}

        <div className="grid min-h-64 grid-cols-1 gap-4 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
          <div className="overflow-x-auto rounded-lg border">
            <table className="w-full text-left text-xs">
              <thead className="bg-muted/40 text-muted-foreground">
                <tr>
                  <th className="px-2 py-1.5">Command</th>
                  <th className="px-2 py-1.5">Status</th>
                  <th className="px-2 py-1.5">PID</th>
                  <th className="px-2 py-1.5">Started</th>
                </tr>
              </thead>
              <tbody>
                {jobs.map((job) => (
                  <tr
                    key={job.id}
                    onClick={() => select(job)}
                    aria-selected={job.id === selectedId}
                    className={`cursor-pointer border-t ${job.id === selectedId ? "bg-muted" : ""}`}
                  >
                    <td className="max-w-48 truncate px-2 py-1.5 font-mono">{job.command}</td>
                    <td className={`px-2 py-1.5 ${statusTone[job.status]}`}>{job.status}</td>
                    <td className="px-2 py-1.5 tabular-nums">{job.pid || "—"}</td>
                    <td className="px-2 py-1.5">{utcToLocal(job.startedAt) || job.startedAt}</td>
                  </tr>
                ))}
                {jobs.length === 0 && !loading ? (
                  <tr>
                    <td colSpan={4} className="px-2 py-4 text-center text-muted-foreground">
                      No jobs yet. Start one from chat with <code>shell_job_start</code>.
                    </td>
                  </tr>
                ) : null}
              </tbody>
            </table>
          </div>

          <div className="flex min-w-0 flex-col rounded-lg border">
            <div className="flex items-center justify-between gap-2 border-b bg-muted/40 px-3 py-1.5">
              <span className="min-w-0 flex-1 truncate text-xs text-muted-foreground">
                {selected ? selected.command : "Select a job to see its log"}
              </span>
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
            <pre className="min-h-48 flex-1 overflow-auto whitespace-pre-wrap break-all p-3 font-mono text-xs">
              {tail?.lines.join("\n") ?? ""}
            </pre>
          </div>
        </div>
      </CardContent>
    </Card>
  )
}
