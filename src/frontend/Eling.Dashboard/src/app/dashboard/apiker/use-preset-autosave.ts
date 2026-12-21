"use client"

import { useCallback, useEffect, useRef, useState } from "react"

/** What the small status line under the request says about the preset write. */
export type AutosaveState = "idle" | "saving" | "saved" | "error" | "conflict"

type Args<T> = {
  /** The preset whose inputs are being edited, or null when the active tab is not a preset. */
  presetId: string | null
  /** The tab's current inputs; every change re-arms the debounce. */
  inputs: T
  /** Writes the inputs; a rejection turns the status to "error" (or "conflict"). */
  save: (presetId: string, inputs: T) => Promise<unknown>
  /** Quiet period before a write, in ms. */
  delay?: number
  /** False until the caller restored the tab's inputs; nothing is written before that. */
  hydrated?: boolean
  /** False while the tab still matches the server copy; nothing is written then. */
  dirty?: boolean
  /** Tells a version conflict (the server holds a newer copy) from a plain failure. */
  isConflict?: (error: unknown) => boolean
}

export type AutosaveHandle = {
  state: AutosaveState
  /** Sends the newest payload again after a failure. */
  retry: () => void
}

/**
 * Debounced autosave of an open preset's edited inputs. Every keystroke
 * re-arms the timer and only the newest payload is sent; a failure is visible
 * (state "error") and retry() sends again. The payload is read from refs at
 * fire time, so a timer that outlives a tab switch never writes stale inputs
 * under the new preset.
 */
export function usePresetAutosave<T>({ presetId, inputs, save, delay = 600, hydrated = true, dirty = true, isConflict }: Args<T>): AutosaveHandle {
  // The status belongs to the preset it was written for: switching tabs shows
  // "idle" instead of the previous tab's saved/error line.
  const [status, setStatus] = useState<{ presetId: string; state: AutosaveState } | null>(null)
  const latest = useRef({ presetId, inputs })
  const saveRef = useRef(save)
  const conflictRef = useRef(isConflict)
  const inFlight = useRef(false)
  // A change that landed during a save: only the newest payload is written, once it completes.
  const queued = useRef(false)
  // A stable key for the debounce: a re-render with the same values must not
  // re-arm the timer (the status updates themselves would never let it fire).
  const payloadKey = JSON.stringify(inputs)

  // Refs are synced in an effect, never written during render.
  useEffect(() => {
    latest.current = { presetId, inputs }
    saveRef.current = save
    conflictRef.current = isConflict
  })

  const write = useCallback(async () => {
    if (inFlight.current) {
      queued.current = true
      return
    }
    inFlight.current = true
    try {
      // A change during the save only marks the queue; the loop then sends the
      // newest payload once instead of dropping it or sending every step.
      do {
        queued.current = false
        const { presetId: id, inputs: payload } = latest.current
        if (!id) return
        setStatus({ presetId: id, state: "saving" })
        try {
          await saveRef.current(id, payload)
          if (!queued.current) setStatus({ presetId: id, state: "saved" })
        } catch (error) {
          if (!queued.current) setStatus({ presetId: id, state: conflictRef.current?.(error) ? "conflict" : "error" })
        }
      } while (queued.current)
    } finally {
      inFlight.current = false
    }
  }, [])

  useEffect(() => {
    if (!presetId || !hydrated || !dirty) return
    const timer = setTimeout(() => void write(), delay)
    return () => clearTimeout(timer)
  }, [presetId, hydrated, dirty, payloadKey, delay, write])

  return {
    state: presetId !== null && status?.presetId === presetId ? status.state : "idle",
    retry: () => void write(),
  }
}
