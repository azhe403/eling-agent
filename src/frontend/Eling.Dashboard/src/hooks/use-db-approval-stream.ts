"use client"

import { useEffect, useRef } from "react"

import { subscribeDashboardEvents } from "@/hooks/dashboard-events"

/**
 * Calls back when an approval queue (tool or Apiker) may have changed; the
 * caller re-reads what it shows over REST. The signal rides the shared
 * dashboard event stream, so listening here opens no connection of its own.
 */
export function useDbApprovalStream(onChange: () => void): void {
  const callback = useRef(onChange)

  // Refs are synced in an effect, never written during render.
  useEffect(() => {
    callback.current = onChange
  })

  useEffect(() => subscribeDashboardEvents({ onApprovals: () => callback.current() }), [])
}
