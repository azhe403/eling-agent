"use client"

import { useEffect, useRef } from "react"

/**
 * One shared subscription to the approval queue's signal-only stream
 * (`GET /api/db-approvals/stream`). A frame carries no data: every listener
 * just reloads what it shows over the REST routes. Apiker approvals also signal here.
 *
 * One EventSource per tab, however many components listen - the sidebar badge
 * and the approvals page both do, and browsers allow only a few open streams
 * per address. While the stream is down (or the browser has no EventSource)
 * a slow poll keeps the listeners fresh instead of going blind; a reconnect
 * notifies once so a change missed during the gap is caught up.
 */

type Listener = () => void

const listeners = new Set<Listener>()
let eventSource: EventSource | null = null
let slowPoll: ReturnType<typeof setInterval> | null = null
let reconnect: ReturnType<typeof setTimeout> | null = null

const SLOW_POLL_MS = 30_000
const RECONNECT_MS = 5_000

function notify() {
  for (const listener of listeners) listener()
}

function stopSlowPoll() {
  if (slowPoll !== null) {
    clearInterval(slowPoll)
    slowPoll = null
  }
}

function startSlowPoll() {
  if (slowPoll !== null) return
  slowPoll = setInterval(() => {
    if (!document.hidden) notify()
  }, SLOW_POLL_MS)
}

function connect() {
  if (typeof EventSource === "undefined" || eventSource !== null) return
  eventSource = new EventSource("/api/db-approvals/stream")
  eventSource.onopen = () => {
    stopSlowPoll()
    // A frame may have been missed while the stream was down.
    notify()
  }
  eventSource.onmessage = () => notify()
  eventSource.onerror = () => {
    startSlowPoll()
    // The browser retries a live source itself; a closed one is rebuilt here.
    if (eventSource?.readyState === EventSource.CLOSED) {
      eventSource.close()
      eventSource = null
      reconnect = setTimeout(connect, RECONNECT_MS)
    }
  }
}

function teardown() {
  eventSource?.close()
  eventSource = null
  stopSlowPoll()
  if (reconnect !== null) {
    clearTimeout(reconnect)
    reconnect = null
  }
}

export function useDbApprovalStream(onChange: () => void): void {
  const callback = useRef(onChange)

  // Refs are synced in an effect, never written during render.
  useEffect(() => {
    callback.current = onChange
  })

  useEffect(() => {
    const listener = () => callback.current()
    listeners.add(listener)
    if (listeners.size === 1) connect()
    if (typeof EventSource === "undefined") startSlowPoll()

    return () => {
      listeners.delete(listener)
      if (listeners.size === 0) teardown()
    }
  }, [])
}
