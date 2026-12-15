"use client"

import { useCallback, useEffect, useRef } from "react"

export const RETRY_BASE_MS = 2_000
export const RETRY_MAX_MS = 30_000

/** The wait before retry number `attempt` (1-based): 2s, 4s, 8s ... capped at 30s. */
export function retryDelay(attempt: number, baseMs = RETRY_BASE_MS, maxMs = RETRY_MAX_MS): number {
  if (attempt < 1) return 0
  return Math.min(maxMs, baseMs * 2 ** (attempt - 1))
}

type Options = { baseMs?: number; maxMs?: number }

/**
 * Retries a failed load on a doubling delay. `failures` is the page's
 * consecutive failure count: 0 clears the wait, and every new failure schedules
 * the next attempt. `retryNow` drops the wait and tries at once.
 */
export function useAutoRetry(failures: number, retry: () => void, options: Options = {}) {
  const { baseMs = RETRY_BASE_MS, maxMs = RETRY_MAX_MS } = options
  const delay = failures > 0 ? retryDelay(failures, baseMs, maxMs) : null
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

  return { attempt: failures, retryInMs: delay, retryNow }
}
