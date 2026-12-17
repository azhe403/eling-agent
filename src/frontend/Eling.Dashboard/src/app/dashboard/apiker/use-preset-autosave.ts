"use client"

import { useCallback, useEffect, useRef, useState } from "react"

/** What the small status line under the request says about the preset write. */
export type AutosaveState = "idle" | "saving" | "saved" | "error"

type Args<T> = {
  /** The preset whose inputs are being edited, or null when the active tab is not a preset. */
  presetId: string | null
  /** The tab's current inputs; every change re-arms the debounce. */
  inputs: T
  /** Writes the inputs; a rejection turns the status to "error". */
  save: (presetId: string, inputs: T) => Promise<unknown>
  /** Quiet period before a write, in ms. */
  delay?: number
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
export function usePresetAutosave<T>({ presetId, inputs, save, delay = 600 }: Args<T>): AutosaveHandle {
  // The status belongs to the preset it was written for: switching tabs shows
  // "idle" instead of the previous tab's saved/error line.
  const [status, setStatus] = useState<{ presetId: string; state: AutosaveState } | null>(null)
  const latest = useRef({ presetId, inputs })
  const saveRef = useRef(save)
  const inFlight = useRef(false)
  // A stable key for the debounce: a re-render with the same values must not
  // re-arm the timer (the status updates themselves would never let it fire).
  const payloadKey = JSON.stringify(inputs)

  // Refs are synced in an effect, never written during render.
  useEffect(() => {
    latest.current = { presetId, inputs }
    saveRef.current = save
  })

  const write = useCallback(async () => {
    const { presetId: id, inputs: payload } = latest.current
    if (!id || inFlight.current) return
    inFlight.current = true
    setStatus({ presetId: id, state: "saving" })
    try {
      await saveRef.current(id, payload)
      setStatus({ presetId: id, state: "saved" })
    } catch {
      setStatus({ presetId: id, state: "error" })
    } finally {
      inFlight.current = false
    }
  }, [])

  useEffect(() => {
    if (!presetId) return
    const timer = setTimeout(() => void write(), delay)
    return () => clearTimeout(timer)
  }, [presetId, payloadKey, delay, write])

  return {
    state: presetId !== null && status?.presetId === presetId ? status.state : "idle",
    retry: () => void write(),
  }
}
