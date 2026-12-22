"use client"

import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { RefreshCw } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { useLogTail } from "@/hooks/use-log-tail"
import { apiFetch, ApiError } from "@/lib/api"
import { LogsViewer } from "./LogsViewer"

interface LogFile {
  name: string
  sizeBytes: number
  lastWriteTimeUtc: string
}

interface ReadResponse {
  file: string
  totalLines: number
  filteredTotal: number
  returned: number
  lines: string[]
}

const LEVELS = ["all", "DEBUG", "INFO", "WARN", "ERROR", "FATAL"] as const

type LogFormat = "text" | "jsonl"

export function Logs() {
  const [stream, setStream] = useState("backend")
  const [date, setDate] = useState("") // empty = active
  const [level, setLevel] = useState<string>("all")
  const [contains, setContains] = useState("")
  const [debouncedContains, setDebouncedContains] = useState("")
  const [tailCount, setTailCount] = useState(500)
  const [files, setFiles] = useState<LogFile[]>([])
  const [history, setHistory] = useState<ReadResponse | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [live, setLive] = useState(false)
  const autoLiveRef = useRef(false)
  const [newLinesCount, setNewLinesCount] = useState(0)
  const [wrap, setWrap] = useState(false)
  const [format, setFormat] = useState<LogFormat>("text")

  const activeFileName = `${stream}.${format === "jsonl" ? "jsonl" : "log"}`

  const [atBottom, setAtBottom] = useState(true)
  const prevLiveLinesRef = useRef(0)

  const liveTail = useLogTail({ level, contains: debouncedContains, enabled: live, tail: tailCount })

  useEffect(() => {
    const t = setTimeout(() => setDebouncedContains(contains), 300)
    return () => clearTimeout(t)
  }, [contains])

  const fetchFiles = useCallback(async () => {
    try {
      const data = await apiFetch<{ files?: LogFile[] } | undefined>(`/api/logs?stream=${stream}`)
      setFiles(data?.files ?? [])
    } catch (e) {
      setError(
        e instanceof ApiError
          ? `Failed to list logs (${e.status})`
          : e instanceof Error
            ? e.message
            : String(e)
      )
    }
  }, [stream])

  // The format is edited on the Settings page; this page only reads it, to know
  // which active file name to leave out of the date picker.
  const fetchFormat = useCallback(async () => {
    try {
      const data = await apiFetch<{ format?: string } | undefined>("/api/logs/config")
      setFormat(data?.format === "jsonl" ? "jsonl" : "text")
    } catch (e) {
      // A non-2xx answer used to be ignored silently; only unexpected
      // failures surface.
      if (!(e instanceof ApiError)) {
        setError(e instanceof Error ? e.message : String(e))
      }
    }
  }, [])

  const fetchHistory = useCallback(async () => {
    setLoading(true)
    setError(null)
    try {
      const qs = new URLSearchParams()
      qs.set("stream", stream)
      if (date) qs.set("date", date)
      if (level !== "all") qs.set("level", level)
      if (debouncedContains) qs.set("contains", debouncedContains)
      qs.set("tail", String(tailCount))
      const data = await apiFetch<ReadResponse | undefined>(`/api/logs/read?${qs.toString()}`)
      setHistory(data ?? null)
      if (!autoLiveRef.current) {
        autoLiveRef.current = true
        setLive(true)
      }
    } catch (e) {
      if (e instanceof ApiError) {
        setError(`Failed to read logs (${e.status})`)
      } else {
        setError(e instanceof Error ? e.message : String(e))
      }
    } finally {
      setLoading(false)
    }
  }, [stream, date, level, debouncedContains, tailCount])

  useEffect(() => {
    const t = setTimeout(() => {
      void fetchFiles()
    }, 0)
    return () => clearTimeout(t)
  }, [fetchFiles])

  useEffect(() => {
    const t = setTimeout(() => {
      void fetchFormat()
    }, 0)
    return () => clearTimeout(t)
  }, [fetchFormat])

  useBackendRecovery(() => {
    setError(null)
    void fetchFiles()
    void fetchFormat()
    if (!live) void fetchHistory()
  })

  useEffect(() => {
    const t = setTimeout(() => {
      if (!live) void fetchHistory()
      else {
        setAtBottom(true)
        setNewLinesCount(0)
      }
    }, 0)
    return () => clearTimeout(t)
  }, [live, fetchHistory])

  useEffect(() => {
    if (live) {
      const diff = liveTail.lines.length - prevLiveLinesRef.current
      if (diff > 0 && !atBottom) {
        setNewLinesCount((c) => c + diff)
      }
      prevLiveLinesRef.current = liveTail.lines.length
    } else {
      prevLiveLinesRef.current = 0
      setNewLinesCount(0)
    }
  }, [live, liveTail.lines.length, atBottom])

  const handleScroll = useCallback((bottom: boolean) => {
    setAtBottom(bottom)
    if (bottom) setNewLinesCount(0)
  }, [])

  const scrollToBottom = useCallback(() => {
    setAtBottom(true)
    setNewLinesCount(0)
  }, [])

  const lines = useMemo<string[]>(() => {
    const base = history?.lines ?? []
    if (!live) return base
    // Live mode keeps the loaded history visible and appends only the lines
    // that are not already in it, so production/global entries don't vanish.
    const seen = new Set(base)
    const extra = liveTail.lines.filter((l) => !seen.has(l))
    return extra.length > 0 ? [...base, ...extra] : base
  }, [live, history, liveTail.lines])

  const contentColumn = "flex min-w-0 w-full flex-1 flex-col gap-4 p-4"

  return (
    <div className="flex w-full flex-col">
      <DashboardHeader label="Logs">
        <span
          className={
            live && liveTail.status === "connected"
              ? "rounded-full bg-emerald-500/15 px-2 py-0.5 text-xs font-medium text-emerald-600 dark:text-emerald-400"
              : "rounded-full bg-muted px-2 py-0.5 text-xs font-medium text-muted-foreground"
          }
          title={live ? liveTail.status : "history"}
        >
          {live ? (liveTail.status === "connected" ? "● Live" : "○ " + liveTail.status) : "History"}
        </span>
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            setAtBottom(true)
            setLoading(true)
            void fetchHistory()
          }}
          disabled={loading || live}
        >
          <RefreshCw className={loading ? "size-4 animate-spin" : "size-4"} />
          <span className="hidden sm:inline-block">Refresh</span>
        </Button>
        <Button
          size="sm"
          variant="outline"
          className={live ? "border-emerald-500/50 bg-emerald-500/15 text-emerald-600 dark:text-emerald-400" : ""}
          onClick={() => setLive((v) => !v)}
        >
          {live ? "Stop" : "Live"}
        </Button>
        <Button
          size="sm"
          variant={wrap ? "default" : "outline"}
          onClick={() => setWrap((v) => !v)}
        >
          Wrap
        </Button>
      </DashboardHeader>

      <div className={contentColumn}>
        <div className="sticky top-16 z-10 flex min-w-0 flex-wrap items-center gap-2 bg-background py-1">
          <Select value={stream} onValueChange={(v) => v && setStream(v)}>
            <SelectTrigger className="w-28"><SelectValue /></SelectTrigger>
            <SelectContent>
              <SelectItem value="backend">backend</SelectItem>
            </SelectContent>
          </Select>

          <Select value={date || "active"} onValueChange={(v) => v && setDate(v === "active" ? "" : v)}>
            <SelectTrigger className="w-40"><SelectValue /></SelectTrigger>
            <SelectContent>
              <SelectItem value="active">Today (active)</SelectItem>
              {files
                .filter((f) => f.name !== activeFileName)
                .map((f) => {
                  const m = f.name.match(/-(\d{4}-\d{2}-\d{2})\.(?:log|jsonl)$/)
                  return m ? <SelectItem key={f.name} value={m[1]}>{m[1]}</SelectItem> : null
                })}
            </SelectContent>
          </Select>

          <Select value={level} onValueChange={(v) => v && setLevel(v)}>
            <SelectTrigger className="w-28"><SelectValue /></SelectTrigger>
            <SelectContent>
              {LEVELS.map((l) => (
                <SelectItem key={l} value={l}>{l}</SelectItem>
              ))}
            </SelectContent>
          </Select>

          <Input
            aria-label="Contains filter"
            className="w-44"
            value={contains}
            onChange={(e) => setContains(e.target.value)}
            placeholder="contains..."
          />

          <Select value={String(tailCount)} onValueChange={(v) => v && setTailCount(Number(v))}>
            <SelectTrigger className="w-24"><SelectValue /></SelectTrigger>
            <SelectContent>
              {[100, 500, 1000, 5000].map((n) => (
                <SelectItem key={n} value={String(n)}>tail {n}</SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        {error && (
          <div className="rounded-lg border border-destructive/50 bg-destructive/10 p-3 text-sm text-destructive">
            {error}
          </div>
        )}

        <div className="relative min-w-0">
          <div className="h-[calc(100vh-12rem)] min-h-[320px] overflow-hidden rounded-xl border">
            <LogsViewer
              lines={lines}
              onScroll={handleScroll}
              autoScroll={atBottom}
              wordWrap={wrap ? "on" : "off"}
              label="Backend log"
            />
          </div>
          {lines.length === 0 && !loading && (
            <div className="pointer-events-none absolute inset-0 p-3 font-mono text-xs text-muted-foreground">
              No matching log lines.
            </div>
          )}
          {newLinesCount > 0 && (
            <button
              onClick={scrollToBottom}
              className="absolute bottom-3 left-1/2 -translate-x-1/2 rounded-full bg-primary px-3 py-1 text-xs text-primary-foreground shadow"
            >
              ↓ {newLinesCount} new lines
            </button>
          )}
        </div>

        <div className="flex justify-between text-xs text-muted-foreground">
          <span>
            {live
              ? `Live · ${lines.length} lines${history ? ` (of ${history.totalLines})` : ""}`
              : history
              ? `Showing ${history.returned} of ${history.filteredTotal} lines · ${history.file}`
              : "—"}
          </span>
          <span>{files.length} files</span>
        </div>
      </div>
    </div>
  )
}
