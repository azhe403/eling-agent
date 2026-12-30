import { openEventSource } from "@/lib/event-source"
import { reportBackendDown } from "@/lib/backend-recovery"

/**
 * The dashboard's one shared event connection (`GET /api/events/stream`).
 * Browsers allow only six connections per host across all tabs, so a live
 * feature adds a topic here instead of opening its own EventSource.
 *
 * Each topic is a named event. `notifications` carries a whole snapshot; the
 * others are bare signals whose listeners re-read what they show over REST.
 * While the stream is down a slow poll keeps the approval listeners fresh, and
 * every (re)connect signals them once so a change missed in the gap is caught up.
 */

export interface DashboardEventListener {
  /** The stream (re)connected. Not called when joining a stream that is already open. */
  onOpen?: () => void
  onNotifications?: (snapshotJson: string) => void
  /** A tool or Apiker approval queue changed. */
  onApprovals?: () => void
  /** The Apiker workspace or its presets changed. */
  onApiker?: () => void
  /** The shared Apiker tree position changed. Only the position is re-read. */
  onApikerTree?: () => void
}

const STREAM_URL = "/api/events/stream"
const SLOW_POLL_MS = 30_000
const RECONNECT_MS = 5_000

const listeners = new Set<DashboardEventListener>()
let eventSource: EventSource | null = null
let slowPoll: ReturnType<typeof setInterval> | null = null
let reconnect: ReturnType<typeof setTimeout> | null = null

function signalApprovals() {
  for (const listener of listeners) listener.onApprovals?.()
}

function stopSlowPoll() {
  if (slowPoll === null) return
  clearInterval(slowPoll)
  slowPoll = null
}

function startSlowPoll() {
  if (slowPoll !== null) return
  slowPoll = setInterval(() => {
    if (!document.hidden) signalApprovals()
  }, SLOW_POLL_MS)
}

function connect() {
  reconnect = null
  if (eventSource !== null) return
  if (typeof EventSource === "undefined") {
    startSlowPoll()
    return
  }
  const source = openEventSource(STREAM_URL)
  eventSource = source
  source.onopen = () => {
    stopSlowPoll()
    for (const listener of listeners) listener.onOpen?.()
    signalApprovals()
  }
  source.addEventListener("notifications", (event) => {
    for (const listener of listeners) listener.onNotifications?.(event.data)
  })
  source.addEventListener("approvals", signalApprovals)
  source.addEventListener("apiker", () => {
    for (const listener of listeners) listener.onApiker?.()
  })
  source.addEventListener("apiker-tree", () => {
    for (const listener of listeners) listener.onApikerTree?.()
  })
  source.onerror = () => {
    reportBackendDown()
    startSlowPoll()
    // The browser retries a live source itself; a closed one is rebuilt here.
    if (source.readyState !== EventSource.CLOSED || eventSource !== source) return
    eventSource = null
    reconnect = setTimeout(connect, RECONNECT_MS)
  }
}

function teardown() {
  eventSource?.close()
  eventSource = null
  stopSlowPoll()
  if (reconnect !== null) clearTimeout(reconnect)
  reconnect = null
}

/** Joins the shared stream; the returned function leaves it. The last one out closes it. */
export function subscribeDashboardEvents(listener: DashboardEventListener): () => void {
  listeners.add(listener)
  if (listeners.size === 1) connect()
  return () => {
    if (listeners.delete(listener) && listeners.size === 0) teardown()
  }
}
