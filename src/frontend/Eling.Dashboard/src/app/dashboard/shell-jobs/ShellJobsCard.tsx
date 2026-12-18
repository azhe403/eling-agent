"use client"

import { useCallback, useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react"
import { AlertCircle, ArrowDown, ArrowUp, Bell, BellOff, Loader2, Play, RotateCw, Square, Tag, Trash2 } from "lucide-react"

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
import { ButtonGroup } from "@/components/ui/button-group"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Switch } from "@/components/ui/switch"
import { selectAll, type WorkspaceSelection } from "@/components/workspaces/selection"
import { utcToLocal } from "@/lib/date-utils"
import { usePersistedState, loadPageParam, savePageParam } from "@/lib/persisted-state"

import { stripAnsi } from "./ansi"
import { LogEditor } from "./LogEditor"
import {
  DEFAULT_JOB_ORDER,
  DEFAULT_JOB_SORT,
  JOB_ORDERS,
  JOB_SORT_COPY,
  JOB_SORT_KEYS,
  type JobSortKey,
  jobSortQuery,
  workspaceName,
} from "./job-sorting"
import { jobInWorkspace } from "./shell-jobs-scope"
import { detectLogHealth, type LogHealthKind } from "./log-health"
import { parseHealthUrl, probeJobHealth, type HealthProbe } from "./health-probe"
import {
  type ShellJobLogTail,
  type ShellJobRecord,
  type ShellJobRestartPolicy,
  forgetJob,
  jobStreamUrl,
  listJobs,
  restartJob,
  setJobPolicy,
  startJob,
  stopJob,
  tailJob,
} from "./shell-jobs-client"

/** Status colors stay restrained: the badge is a hint, not the main event. */
const statusTone: Record<ShellJobRecord["status"], string> = {
  Running: "text-emerald-600",
  Exited: "text-muted-foreground",
  Stopped: "text-muted-foreground",
  Lost: "text-destructive",
}

/** Log health is a warning about the output, never a change of the job status. */
const logHealthTone: Record<LogHealthKind, string> = {
  "build-error": "border-amber-600/40 bg-amber-600/10 text-amber-600",
  exception: "border-destructive/40 bg-destructive/10 text-destructive",
  crash: "border-destructive/40 bg-destructive/10 text-destructive",
}

/** The most lines kept in the viewer while a stream appends to it. */
const MAX_LOG_LINES = 2_000

/** Docker-style names; the server enum carries exactly these values. */
const POLICY_LABELS: Record<ShellJobRestartPolicy, string> = {
  Off: "Off",
  Always: "Always",
  UnlessStopped: "Unless stopped",
  OnFailure: "On failure",
}
const POLICIES = Object.keys(POLICY_LABELS) as ShellJobRestartPolicy[]

/** Split between the job list and the log: the default, the floor, and a cap for when the container width is unknown. */
const DEFAULT_LIST_WIDTH = 420
const MIN_LIST_WIDTH = 280
const FALLBACK_MAX_LIST_WIDTH = 960

/** localStorage param for the "ask before restart" preference; the default is on. */
const ASK_RESTART_PARAM = "ask-restart"

/** A small row action: it never selects the job around it, only does its one thing. */
function RowAction({
  label,
  title,
  disabled,
  onClick,
  children,
}: {
  label: string
  title: string
  disabled: boolean
  onClick: () => void
  children: ReactNode
}) {
  return (
    <button
      type="button"
      aria-label={label}
      title={title}
      disabled={disabled}
      onClick={(event) => {
        // The row is a selection control; the action must not open it.
        event.stopPropagation()
        onClick()
      }}
      className="cursor-pointer rounded p-1 text-muted-foreground hover:bg-background hover:text-foreground disabled:cursor-not-allowed disabled:opacity-50"
    >
      {children}
    </button>
  )
}

type WrapMode = "on" | "off"

/** The job registry is global; `workspaceSelection` only narrows what this view shows. */
export function ShellJobsCard({ workspaceSelection = selectAll() }: { workspaceSelection?: WorkspaceSelection } = {}) {
  const [jobs, setJobs] = useState<ShellJobRecord[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [tail, setTail] = useState<ShellJobLogTail | null>(null)
  const [paused, setPaused] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  // Kept apart from `error`: a healthy list poll must not erase a log or action error.
  const [listError, setListError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  // Start and Restart both rerun a known job; confirmation guards the side effects.
  const [confirmAction, setConfirmAction] = useState<{ kind: "start" | "restart"; jobId: string } | null>(null)
  // "Don't ask again" is a per-client preference, and the toolbar toggle is the
  // way back, so it can never become a trap.
  const [askBeforeRestart, setAskBeforeRestart] = useState(true)
  const [dontAskAgain, setDontAskAgain] = useState(false)
  useEffect(() => {
    setAskBeforeRestart(loadPageParam("shell-jobs", ASK_RESTART_PARAM) !== "off")
  }, [])
  const saveAskBeforeRestart = (ask: boolean) => {
    setAskBeforeRestart(ask)
    savePageParam("shell-jobs", ASK_RESTART_PARAM, ask ? "on" : "off")
  }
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
  const [wordWrap, setWordWrap] = usePersistedState<WrapMode>({
    page: "shell-jobs",
    param: "wrap",
    defaultValue: "on",
    allowed: ["on", "off"],
  })
  const jobNeedle = jobQuery.trim().toLowerCase()
  // docs/sorting-standard.md: URL, then storage, then Name A to Z. The server
  // arranges the rows; the client only filters them.
  const [jobSort, setJobSort] = usePersistedState<JobSortKey>({
    page: "shell-jobs",
    param: "sort",
    defaultValue: DEFAULT_JOB_SORT,
    allowed: JOB_SORT_KEYS,
  })
  const [jobOrder, setJobOrder] = usePersistedState<(typeof JOB_ORDERS)[number]>({
    page: "shell-jobs",
    param: "order",
    defaultValue: DEFAULT_JOB_ORDER,
    allowed: JOB_ORDERS,
  })
  const sortQuery = jobSortQuery(jobSort, jobOrder)
  // The rows keep the server's order; the scope and the search only drop rows.
  const scopedJobs = jobs.filter((job) => jobInWorkspace(job, workspaceSelection))
  const visibleJobs = scopedJobs.filter((job) =>
    `${job.command} ${job.pid} ${job.status} ${job.tag ?? ""} ${workspaceName(job.workingDirectory)}`.toLowerCase().includes(jobNeedle),
  )
  // Not trimmed: leading or trailing spaces can be part of what is searched for.
  const logNeedle = logQuery.toLowerCase()
  // Colour codes are dropped before the lines are searched, so the search
  // matches the words the reader sees, not the escape bytes between them.
  // The editor still receives the raw lines and paints the colours as ranges.
  const logRows = (tail?.lines ?? []).map((raw) => ({ raw, clean: stripAnsi(raw) }))
  const logLines = logRows.map((row) => row.clean)
  // Derived from the tail on every render: it clears itself when the log
  // recovers or the job restarts, and the job status is left alone.
  const logHealth = detectLogHealth(logLines)

  // A command that names a local port is probed on the standard paths every
  // 12 s, and only while the page is visible; the log heuristic above is the
  // fallback for jobs that serve nothing. Neither changes the job status.
  const healthUrl = selected ? parseHealthUrl(selected.command) : null
  const [probe, setProbe] = useState<HealthProbe | null>(null)
  useEffect(() => {
    setProbe(null)
    if (!healthUrl) return
    let stopped = false
    let timer: number | undefined
    const controller = new AbortController()

    const tick = async () => {
      if (document.visibilityState === "hidden") return
      const result = await probeJobHealth(healthUrl, fetch, controller.signal)
      if (stopped) return
      setProbe(result)
      timer = window.setTimeout(() => void tick(), 12_000)
    }

    void tick()
    const wake = () => {
      if (document.visibilityState === "visible") {
        window.clearTimeout(timer)
        void tick()
      }
    }
    document.addEventListener("visibilitychange", wake)
    return () => {
      stopped = true
      controller.abort()
      window.clearTimeout(timer)
      document.removeEventListener("visibilitychange", wake)
    }
  }, [healthUrl])

  const healthBadge = healthUrl
    ? probe && {
        label:
          probe.kind === "ok"
            ? `health: ok ${probe.path}`
            : probe.kind === "non-2xx"
              ? `health: HTTP ${probe.status ?? "error"} ${probe.path}`
              : "health: unreachable",
        tone:
          probe.kind === "ok"
            ? "border-emerald-600/40 bg-emerald-600/10 text-emerald-600"
            : probe.kind === "non-2xx"
              ? "border-amber-600/40 bg-amber-600/10 text-amber-600"
              : "border-destructive/40 bg-destructive/10 text-destructive",
        summary:
          probe.kind === "unreachable"
            ? `${healthUrl} did not answer on /hc, /health or /healthz.`
            : `${healthUrl}${probe.path} answered ${probe.status}.`,
      }
    : logHealth && {
        label: logHealth.label,
        tone: logHealthTone[logHealth.kind],
        summary: logHealth.summary,
      }
  const matchedRows = logRows.filter((row) => row.clean.toLowerCase().includes(logNeedle))
  const visibleRawLines = matchedRows.map((row) => row.raw)
  const visibleLines = matchedRows.map((row) => row.clean)
  // Scrolling up turns this off and reaching the bottom turns it back on, so
  // reading older lines is not undone by the next poll.
  const [autoScroll, setAutoScroll] = useState(true)

  // Width of the job list; the log takes the rest. The separator writes it.
  const [listWidth, setListWidth] = useState(DEFAULT_LIST_WIDTH)
  const splitContainerRef = useRef<HTMLDivElement>(null)
  const dragRef = useRef<{ pointerId: number; startX: number; startWidth: number } | null>(null)

  const clampListWidth = useCallback((width: number) => {
    const available = splitContainerRef.current?.clientWidth ?? 0
    const max = available > 0 ? Math.round(available * 0.6) : FALLBACK_MAX_LIST_WIDTH
    return Math.min(Math.max(width, MIN_LIST_WIDTH), Math.max(MIN_LIST_WIDTH, max))
  }, [])

  // Returns whether the list was read. The poll uses that to back off while
  // the backend is unreachable instead of hammering it every two seconds.
  const refresh = useCallback(async () => {
    try {
      const rows = await listJobs(sortQuery)
      setJobs(rows)
      setListError(null)
      return true
    } catch (err: unknown) {
      // Keep the first message of a failing streak: retries must not make the
      // banner flicker between slightly different transport errors.
      setListError((current) => current ?? (err instanceof Error ? err.message : "Unknown error."))
      return false
    } finally {
      setLoading(false)
    }
  }, [sortQuery])

  // Jobs are started and ended by other processes, and the backend only learns
  // that a process died when the list is read, so the list is polled rather than
  // pushed. The next poll is scheduled after the previous one settles, so slow
  // responses never overlap. A failing read backs off (2s, 5s, 10s, then every
  // 30s) and the first success clears the banner and returns to the fast poll;
  // a hidden page stops retrying and its return retries at once. The first call
  // is deferred to a microtask for the repo's react-hooks lint rule.
  useEffect(() => {
    let stopped = false
    let running = false
    let failures = 0
    let timer: number | undefined
    const backoff = [2_000, 5_000, 10_000, 30_000]

    const schedule = () => {
      window.clearTimeout(timer)
      timer = undefined
      if (stopped || document.visibilityState === "hidden") return
      const delay = failures === 0 ? 2_000 : backoff[Math.min(failures - 1, backoff.length - 1)]
      timer = window.setTimeout(() => void poll(), delay)
    }

    const poll = async () => {
      if (stopped || running) return
      window.clearTimeout(timer)
      timer = undefined
      running = true
      try {
        failures = (await refresh()) ? 0 : failures + 1
      } finally {
        running = false
        schedule()
      }
    }

    const wake = () => {
      if (document.visibilityState === "visible" && !running) void poll()
    }
    document.addEventListener("visibilitychange", wake)
    window.addEventListener("focus", wake)

    void Promise.resolve().then(poll)
    return () => {
      stopped = true
      window.clearTimeout(timer)
      document.removeEventListener("visibilitychange", wake)
      window.removeEventListener("focus", wake)
    }
  }, [refresh])

  // A running job streams over server-sent events, so a line shows up as soon
  // as the job writes it. Pause closes the stream and resuming opens a new one,
  // which starts with the current tail. A finished job never changes, so its
  // log is fetched once, and that also loads the final lines when a job ends
  // while it is open (the list poll flips its status and re-runs this effect).
  const running = selected?.status === "Running"
  useEffect(() => {
    if (!selectedId) return

    if (!running) {
      let cancelled = false
      tailJob(selectedId)
        .then((log) => {
          if (cancelled) return
          setTail(log)
          setError(null)
        })
        .catch((err: unknown) => {
          if (!cancelled) setError(err instanceof Error ? err.message : "Unknown error.")
        })
      return () => {
        cancelled = true
      }
    }

    if (paused) return

    const source = new EventSource(jobStreamUrl(selectedId))
    source.onmessage = (event: MessageEvent<string>) => {
      const frame = JSON.parse(event.data) as { reset: boolean; lines: string[]; status: ShellJobRecord["status"] }
      setTail((prev) => ({
        jobId: selectedId,
        status: frame.status,
        truncated: false,
        nextOffset: 0,
        lines: frame.reset ? frame.lines : [...(prev?.lines ?? []), ...frame.lines].slice(-MAX_LOG_LINES),
      }))
      setError(null)
    }
    // Only the list poll decides a job has ended; the stream just stops.
    source.addEventListener("end", () => {
      source.close()
      void refresh()
    })
    source.onerror = () => {
      if (source.readyState === EventSource.CLOSED) setError("The log stream was closed.")
    }
    return () => source.close()
  }, [selectedId, running, paused, refresh])
  const select = (job: ShellJobRecord) => {
    setAutoScroll(true)
    setSelectedId(job.id)
    setTail(null)
    setError(null)
  }

  // One action path for the row buttons and the detail toolbar. Stop and
  // Forget run at once (the detail panel never confirmed them); Start and
  // Restart go through the dialog because side effects can repeat.
  const runAction = async (jobId: string, kind: "start" | "restart" | "stop" | "forget") => {
    if (busy) return
    setBusy(true)
    try {
      let rerunId: string | null = null
      if (kind === "stop") await stopJob(jobId)
      else if (kind === "forget") {
        await forgetJob(jobId)
        if (selectedId === jobId) {
          setSelectedId(null)
          setTail(null)
        }
      } else {
        const launched = kind === "start" ? await startJob(jobId) : await restartJob(jobId)
        rerunId = launched.id
      }
      setError(null)
      await refresh()
      // The rerun is a new record; follow it so the policy dropdown shows the
      // configuration it inherited instead of the old, stopped row, and follow
      // its log from the newest line again.
      if (rerunId) {
        setAutoScroll(true)
        setSelectedId(rerunId)
        setTail(null)
      }
    } catch (err: unknown) {
      // Inline above the split, never a modal over the list: the banner stays readable.
      setError(err instanceof Error ? err.message : "Unknown error.")
    } finally {
      setBusy(false)
    }
  }

  // Start and Restart share the dialog; with the preference off they run like
  // Confirm, which is the point of not asking again.
  const requestAction = (kind: "start" | "restart", jobId: string) => {
    if (!askBeforeRestart) {
      void runAction(jobId, kind)
      return
    }

    setDontAskAgain(false)
    setConfirmAction({ kind, jobId })
  }

  // The policy is what the supervisor acts on, so it is saved on its own
  // request instead of waiting for a Start/Stop.
  const changePolicy = async (policy: ShellJobRestartPolicy) => {
    if (!selected || busy || policy === selected.restartPolicy) return
    setBusy(true)
    try {
      await setJobPolicy(selected.id, policy)
      setError(null)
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
        <CardTitle>Shell Jobs</CardTitle>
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

        <div
          ref={splitContainerRef}
          style={{ "--job-list-width": `${listWidth}px` } as CSSProperties}
          className="grid min-h-0 flex-1 grid-cols-1 grid-rows-[minmax(0,2fr)_minmax(0,3fr)] gap-4 lg:grid-cols-[var(--job-list-width,420px)_6px_minmax(0,1fr)] lg:grid-rows-[minmax(0,1fr)] lg:gap-2">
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
              <div role="group" aria-label="Sort jobs" className="mt-1.5 flex flex-wrap items-center gap-1">
                {JOB_SORT_KEYS.map((key) => (
                  <button
                    key={key}
                    type="button"
                    aria-pressed={jobSort === key}
                    title={JOB_SORT_COPY[key].title}
                    onClick={() => setJobSort(key)}
                    className={
                      "cursor-pointer rounded-md border px-2 py-0.5 text-[11px] font-medium " +
                      (jobSort === key
                        ? "border-border/60 bg-background text-foreground shadow-sm"
                        : "border-border/40 bg-background/40 text-muted-foreground hover:bg-background hover:text-foreground")
                    }
                  >
                    {JOB_SORT_COPY[key].label}
                  </button>
                ))}
                <span aria-hidden className="mx-0.5 h-4 w-px bg-border" />
                <button
                  type="button"
                  aria-pressed={jobOrder === "desc"}
                  aria-label={jobOrder === "asc" ? "Sort descending" : "Sort ascending"}
                  title={jobOrder === "asc" ? "Sort descending" : "Sort ascending"}
                  onClick={() => setJobOrder(jobOrder === "asc" ? "desc" : "asc")}
                  className="cursor-pointer rounded-md border border-border/40 bg-background/40 px-1.5 py-0.5 text-muted-foreground hover:bg-background hover:text-foreground"
                >
                  {jobOrder === "asc" ? <ArrowUp className="h-3 w-3" /> : <ArrowDown className="h-3 w-3" />}
                </button>
              </div>
            </div>
            <div className="divide-y overflow-y-auto">
              {visibleJobs.map((job) => (
                <div
                  key={job.id}
                  data-job-row={job.id}
                  className={`flex min-h-16 items-center transition-colors ${job.id === selectedId ? "bg-muted" : "hover:bg-muted/40"}`}
                >
                <button
                  type="button"
                  onClick={() => select(job)}
                  aria-pressed={job.id === selectedId}
                  className="block min-w-0 flex-1 self-stretch overflow-hidden px-2.5 py-1 text-left"
                >
                  {/* Three lines, a minimum height. The command is the point of
                      the row, so it gets two lines and a tooltip instead of a
                      column narrow enough that every row reads "mise exec --". */}
                  <span className="line-clamp-2 min-w-0 break-words font-mono text-[11px] leading-tight" title={job.command}>
                    {job.command}
                  </span>
                  <div className="mt-0.5 flex min-w-0 flex-wrap items-center gap-1.5 text-[10px] leading-none text-muted-foreground">
                    <span className="min-w-0 truncate" data-column="workspace" title={job.workingDirectory}>
                      {workspaceName(job.workingDirectory)}
                    </span>
                    {job.tag ? (
                      <span
                        title={job.tag}
                        className="flex min-w-0 items-center gap-0.5 rounded bg-muted px-1 py-px text-[10px] font-medium text-foreground/80"
                      >
                        <Tag aria-hidden className="size-2.5 shrink-0" />
                        <span className="break-words">{job.tag}</span>
                      </span>
                    ) : null}
                  </div>
                  <div className="mt-0.5 flex min-w-0 flex-wrap items-center gap-1.5 text-[10px] leading-none text-muted-foreground">
                    <span className={`shrink-0 rounded bg-muted px-1 py-px font-medium ${statusTone[job.status]}`}>
                      {job.status}
                    </span>
                    {job.restartPolicy !== "Off" ? (
                      <span className="shrink-0" title={`Auto start: ${POLICY_LABELS[job.restartPolicy]}`}>
                        ↻ {POLICY_LABELS[job.restartPolicy]}
                      </span>
                    ) : null}
                    {job.id === selectedId && healthBadge ? (
                      <span
                        title={healthBadge.summary}
                        className={`shrink-0 rounded border px-1 py-px font-medium ${healthBadge.tone}`}
                      >
                        {healthBadge.label}
                      </span>
                    ) : null}
                    <span aria-hidden className="shrink-0">·</span>
                    <span className="shrink-0 tabular-nums">PID {job.pid || "—"}</span>
                    <span aria-hidden className="shrink-0">·</span>
                    <span className="shrink-0 whitespace-nowrap tabular-nums">{utcToLocal(job.startedAt) || job.startedAt}</span>
                  </div>
                </button>
                {/* Compact actions for the job itself: the row does not have to
                    be opened first. Stop/Forget act at once (as in the detail
                    toolbar); Start/Restart reuse its confirmation. */}
                <div className="flex shrink-0 items-center gap-0.5 pr-1.5">
                  {job.status === "Running" ? (
                    <RowAction label={`Stop ${job.id}`} title="Stop" disabled={busy} onClick={() => void runAction(job.id, "stop")}>
                      <Square className="size-3" />
                    </RowAction>
                  ) : (
                    <RowAction
                      label={`Start ${job.id}`}
                      title="Start"
                      disabled={busy}
                      onClick={() => requestAction("start", job.id)}
                    >
                      <Play className="size-3" />
                    </RowAction>
                  )}
                  <RowAction
                    label={`Restart ${job.id}`}
                    title="Restart"
                    disabled={busy}
                    onClick={() => requestAction("restart", job.id)}
                  >
                    <RotateCw className="size-3" />
                  </RowAction>
                  {job.status !== "Running" ? (
                    <RowAction label={`Forget ${job.id}`} title="Forget" disabled={busy} onClick={() => void runAction(job.id, "forget")}>
                      <Trash2 className="size-3" />
                    </RowAction>
                  ) : null}
                </div>
                </div>
              ))}
              {jobs.length === 0 && !loading ? (
                <div className="px-3 py-4 text-center text-xs text-muted-foreground">
                  No jobs yet. Start one from chat with <code>shell_job_start</code>.
                </div>
              ) : null}
              {jobs.length > 0 && scopedJobs.length === 0 ? (
                <div className="px-3 py-4 text-center text-xs text-muted-foreground">No jobs in the selected workspaces.</div>
              ) : null}
              {scopedJobs.length > 0 && visibleJobs.length === 0 ? (
                <div className="px-3 py-4 text-center text-xs text-muted-foreground">No jobs match.</div>
              ) : null}
            </div>
          </div>

          <div
            role="separator"
            aria-orientation="vertical"
            aria-label="Resize job list"
            aria-valuenow={listWidth}
            aria-valuemin={MIN_LIST_WIDTH}
            tabIndex={0}
            onPointerDown={(event) => {
              dragRef.current = { pointerId: event.pointerId, startX: event.clientX, startWidth: listWidth }
              event.currentTarget.setPointerCapture?.(event.pointerId)
              event.preventDefault()
            }}
            onPointerMove={(event) => {
              const drag = dragRef.current
              if (!drag || drag.pointerId !== event.pointerId) return
              setListWidth(clampListWidth(drag.startWidth + event.clientX - drag.startX))
            }}
            onPointerUp={() => {
              dragRef.current = null
            }}
            onPointerCancel={() => {
              dragRef.current = null
            }}
            onDoubleClick={() => setListWidth(DEFAULT_LIST_WIDTH)}
            onKeyDown={(event) => {
              if (event.key === "ArrowLeft") {
                event.preventDefault()
                setListWidth((width) => clampListWidth(width - 16))
              } else if (event.key === "ArrowRight") {
                event.preventDefault()
                setListWidth((width) => clampListWidth(width + 16))
              } else if (event.key === "Home") {
                event.preventDefault()
                setListWidth(DEFAULT_LIST_WIDTH)
              }
            }}
            className="hidden cursor-col-resize touch-none rounded bg-border hover:bg-foreground/30 focus-visible:bg-foreground/40 focus-visible:outline-none lg:block"
          />

          <div className="flex min-h-0 min-w-0 flex-col rounded-lg border">
            <div className="border-b bg-muted/40">
              {/* The command gets its own line: sharing one with every control
                  squeezed it down to a few characters. */}
              <div className="flex min-w-0 items-center gap-2 px-3 pt-1.5">
                <span
                  className="min-w-0 flex-1 truncate font-mono text-xs text-muted-foreground"
                  title={selected?.command}
                >
                  {selected ? selected.command : "Select a job to see its log"}
                </span>
                {healthBadge ? (
                  <span
                    title={healthBadge.summary}
                    className={`shrink-0 rounded border px-1 py-px text-[10px] font-medium ${healthBadge.tone}`}
                  >
                    {healthBadge.label}
                  </span>
                ) : null}
                {logNeedle && tail ? (
                  <span className="shrink-0 text-xs tabular-nums text-muted-foreground">
                    {visibleLines.length} of {logLines.length} lines
                  </span>
                ) : null}
              </div>
              <div className="flex flex-wrap items-center gap-2 px-3 pb-1.5 pt-1">
              <Input
                type="search"
                value={logQuery}
                onChange={(event) => setLogQuery(event.target.value)}
                placeholder="Search log"
                aria-label="Search log"
                disabled={!selected}
                className="h-7 w-56 min-w-0 text-xs md:text-xs"
              />
              <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                Wrap
                <Switch
                  checked={wordWrap === "on"}
                  onCheckedChange={(enabled) => setWordWrap(enabled ? "on" : "off")}
                  aria-label="Line wrap"
                />
              </label>
              <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                Auto scroll
                <Switch checked={autoScroll} onCheckedChange={setAutoScroll} aria-label="Auto scroll" />
              </label>
              <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                Pause
                <Switch checked={paused} onCheckedChange={setPaused} aria-label="Pause" />
              </label>
              <span className="flex items-center gap-1.5">
                <label htmlFor="job-restart-policy" className="text-[10px] text-muted-foreground">
                  Restart policy
                </label>
                <Select
                  value={selected?.restartPolicy ?? "Off"}
                  onValueChange={(value) => void changePolicy(value as ShellJobRestartPolicy)}
                  disabled={!selected || busy}
                >
                  <SelectTrigger id="job-restart-policy" className="h-7 w-36 cursor-pointer text-xs" aria-label="Restart policy">
                    <SelectValue>{() => (selected ? POLICY_LABELS[selected.restartPolicy] : "Restart policy")}</SelectValue>
                  </SelectTrigger>
                  <SelectContent align="end">
                    {POLICIES.map((policy) => (
                      <SelectItem key={policy} value={policy} className="cursor-pointer">
                        {POLICY_LABELS[policy]}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </span>
              {/* The way back from "Don't ask again": one click re-enables the dialog. */}
              <Button
                variant="outline"
                size="sm"
                aria-label="Ask before restart"
                aria-pressed={askBeforeRestart}
                title={
                  askBeforeRestart
                    ? "Start and Restart ask first; click to stop asking"
                    : "Start and Restart run without asking; click to ask again"
                }
                onClick={() => saveAskBeforeRestart(!askBeforeRestart)}
              >
                {askBeforeRestart ? <Bell className="size-3.5" aria-hidden /> : <BellOff className="size-3.5" aria-hidden />}
              </Button>
              <ButtonGroup>
                <Button variant="outline" size="sm" disabled={!selected || busy || selected.status === "Running"} onClick={() => selected && requestAction("start", selected.id)}>
                  Start
                </Button>
                <Button variant="outline" size="sm" disabled={!selected || busy || selected.status !== "Running"} onClick={() => selected && void runAction(selected.id, "stop")}>
                  Stop
                </Button>
                <Button variant="outline" size="sm" disabled={!selected || busy} onClick={() => selected && requestAction("restart", selected.id)}>
                  Restart
                </Button>
                <Button variant="outline" size="sm" disabled={!selected || busy || selected.status === "Running"} onClick={() => selected && void runAction(selected.id, "forget")}>
                  Forget
                </Button>
              </ButtonGroup>
              </div>
            </div>
            <div className="min-h-0 min-w-0 flex-1">
              <LogEditor lines={visibleRawLines} onScroll={setAutoScroll} autoScroll={autoScroll} wordWrap={wordWrap} />
            </div>
          </div>
        </div>
      </CardContent>

      <AlertDialog open={confirmAction !== null} onOpenChange={(open) => { if (!open) setConfirmAction(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{confirmAction?.kind === "start" ? "Start job?" : "Restart job?"}</AlertDialogTitle>
            <AlertDialogDescription>
              The stored command will run again and side effects can repeat.{" "}
              {jobs.find((job) => job.id === confirmAction?.jobId)?.status === "Running" ? "The running process is stopped first. " : ""}
              {confirmAction?.kind === "start" ? "Starting" : "Restarting"} a known job does not reverse prior side effects.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <label className="flex items-center gap-2 text-xs text-muted-foreground">
            <Checkbox
              checked={dontAskAgain}
              onCheckedChange={(checked) => setDontAskAgain(checked === true)}
              aria-label="Don't ask again for restart"
            />
            Don&apos;t ask again for restart
          </label>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer" disabled={busy} onClick={() => setConfirmAction(null)}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer"
              disabled={busy}
              onClick={(event) => {
                event.preventDefault()
                const action = confirmAction
                setConfirmAction(null)
                if (!action) return
                if (dontAskAgain) saveAskBeforeRestart(false)
                void runAction(action.jobId, action.kind)
              }}
            >
              Confirm
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </Card>
  )
}
