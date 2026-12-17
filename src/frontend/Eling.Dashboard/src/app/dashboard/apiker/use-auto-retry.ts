"use client"

import { useCallback, useEffect, useRef } from "react"

import { ApiError } from "@/lib/api"

export const RETRY_BASE_MS = 2_000
export const RETRY_MAX_MS = 30_000
/** Automatic retries stop here; the error stays visible with a manual Retry. */
export const RETRY_MAX_ATTEMPTS = 5

/** The wait before retry number `attempt` (1-based): 2s, 4s, 8s ... capped at 30s. */
export function retryDelay(attempt: number, baseMs = RETRY_BASE_MS, maxMs = RETRY_MAX_MS): number {
  if (attempt < 1) return 0
  return Math.min(maxMs, baseMs * 2 ** (attempt - 1))
}

/**
 * Whether an error can heal by itself: no answer (network), a timeout, or a
 * server fault (5xx). A 4xx is the server's final answer - a request or preset
 * that is gone stays gone - so it is never retried.
 */
export function isTransientError(error: unknown): boolean {
  if (error instanceof ApiError) {
    if (error.code === "not_found") return false
    return error.status >= 500 || error.status === 408 || error.status === 429
  }
  if (error instanceof DOMException) return error.name === "TimeoutError"
  // fetch() rejects with a TypeError when no answer arrived at all.
  return error instanceof TypeError
}

type Options = {
  baseMs?: number
  maxMs?: number
  maxAttempts?: number
  /** False stops the ladder (a final error, or the user closed what failed). */
  enabled?: boolean
}

/**
 * Retries a failed load on a doubling delay, within limits: only while
 * `enabled` says the failure may heal, and at most `maxAttempts` times.
 * `failures` is the page's consecutive failure count: 0 clears the wait, and
 * every new failure schedules the next attempt. `retryNow` drops the wait and
 * tries at once; the timer is cleared on unmount, so a closed page never fires.
 */
export function useAutoRetry(failures: number, retry: () => void, options: Options = {}) {
  const { baseMs = RETRY_BASE_MS, maxMs = RETRY_MAX_MS, maxAttempts = RETRY_MAX_ATTEMPTS, enabled = true } = options
  const exhausted = failures >= maxAttempts
  const delay = failures > 0 && enabled && !exhausted ? retryDelay(failures, baseMs, maxMs) : null
  const retryRef = useRef(retry)
  const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  useEffect(() => { retryRef.current = retry }, [retry])

  useEffect(() => {
    if (delay === null) return
    timerRef.current = setTimeout(() => {
      timerRef.current = null
      retryRef.current()
    }, delay)
    return () => {
      if (timerRef.current !== null) {
        clearTimeout(timerRef.current)
        timerRef.current = null
      }
    }
  }, [delay])

  const retryNow = useCallback(() => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current)
      timerRef.current = null
    }
    retryRef.current()
  }, [])

  return { attempt: failures, retryInMs: delay, retryNow, exhausted }
}
