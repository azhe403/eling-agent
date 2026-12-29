/* eslint-disable react-hooks/set-state-in-effect */
"use client"

import { openEventSource } from "@/lib/event-source"
import { useCallback, useEffect, useRef, useState } from "react"

import { useBackendEpoch } from "@/hooks/use-backend-recovery"

export type LogTailStatus = "connected" | "connecting" | "error" | "idle"

const MAX_BUFFER = 10000

// Map the long level names used in the UI to the short tokens emitted by Serilog.
const LEVEL_TOKENS: Record<string, string[]> = {
  DEBUG: ["DEBUG", "DBG"],
  INFO: ["INFO", "INF"],
  WARN: ["WARN", "WRN"],
  ERROR: ["ERROR", "ERR"],
  FATAL: ["FATAL", "FTL", "CRT", "CRITICAL"],
}

// JSONL lines carry the full Serilog level name in a "Level" field, so the
// bracket tokens above never match them.
const JSONL_LEVELS: Record<string, string[]> = {
  DEBUG: ["Debug"],
  INFO: ["Information"],
  WARN: ["Warning"],
  ERROR: ["Error"],
  FATAL: ["Fatal"],
}

function matchesLevel(line: string, level: string): boolean {
  if (!level || level === "all") return true
  const upper = line.toUpperCase()
  const key = level.toUpperCase()
  if (line.trimStart().startsWith("{")) {
    const names = JSONL_LEVELS[key]
    if (!names) return true
    return names.some((n) => line.includes(`"Level":"${n}"`))
  }
  const tokens = LEVEL_TOKENS[key] ?? [key]
  return tokens.some((t) => upper.includes(`[${t}]`))
}

function matchesContains(line: string, contains: string): boolean {
  if (!contains) return true
  return line.toLowerCase().includes(contains.toLowerCase())
}

// Text lines carry "[env:X]", JSONL lines an "AspNetEnvironment" property.
function matchesEnvironment(line: string, environment: string): boolean {
  if (!environment) return true
  const lower = line.toLowerCase()
  const name = environment.toLowerCase()
  return lower.includes(`[env:${name}]`) || lower.includes(`"aspnetenvironment":"${name}"`)
}

/**
 * Subscribe to /api/logs/tail SSE stream. Appends new lines to `lines`.
 */
export function useLogTail(params: {
  level: string
  contains: string
  /** Environment name to keep; empty keeps every environment. */
  environment?: string
  enabled: boolean
  tail?: number
}): { status: LogTailStatus; lines: string[]; clear: () => void } {
  const [status, setStatus] = useState<LogTailStatus>("idle")
  const [lines, setLines] = useState<string[]>([])
  const esRef = useRef<EventSource | null>(null)

  const clear = useCallback(() => setLines([]), [])

  const epoch = useBackendEpoch()
  const environment = params.environment ?? ""
  useEffect(() => {
    if (!params.enabled) {
      esRef.current?.close()
      esRef.current = null
      setStatus("idle")
      return
    }

    const qs = new URLSearchParams()
    if (params.level && params.level !== "all") qs.set("level", params.level)
    if (params.contains) qs.set("contains", params.contains)
    if (environment) qs.set("environment", environment)
    qs.set("tail", String(params.tail ?? 50))

    let es: EventSource | null = null
    try {
      es = openEventSource(`/api/logs/tail?${qs.toString()}`)
      esRef.current = es
      setStatus("connecting")

      es.onopen = () => setStatus("connected")

      es.onmessage = (event) => {
        if (!event.data) return
        try {
          const parsed = JSON.parse(event.data) as { line?: string }
          const line = parsed.line
          if (!line) return
          // Client-side filter (spec 6.4) aligned with backend tokens.
          if (!matchesLevel(line, params.level)) return
          if (!matchesContains(line, params.contains)) return
          if (!matchesEnvironment(line, environment)) return
          setLines((prev) => {
            const next = [...prev, line]
            return next.length > MAX_BUFFER ? next.slice(next.length - MAX_BUFFER) : next
          })
        } catch (e) {
          console.error("[useLogTail] malformed SSE payload", e)
        }
      }

      es.onerror = (e) => {
        console.error("[useLogTail] EventSource error", e)
        if (es?.readyState === EventSource.CONNECTING) setStatus("connecting")
        else if (es?.readyState === EventSource.CLOSED) setStatus("error")
      }
    } catch (e) {
      console.error("[useLogTail] init failed", e)
      setStatus("error")
    }

    return () => {
      es?.close()
      esRef.current = null
      // Clear on reconnect/param change to avoid duplicate backlog.
      setLines([])
    }
  }, [params.enabled, params.level, params.contains, environment, params.tail, epoch])

  return { status, lines, clear }
}
