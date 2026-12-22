"use client"

import { useEffect, useRef, useSyncExternalStore } from "react"

import { backendEpoch, subscribeBackendRecovery } from "@/lib/backend-recovery"

/** Runs `onRecovered` when the backend answers again after being unreachable. */
export function useBackendRecovery(onRecovered: () => void): void {
  const callback = useRef(onRecovered)

  useEffect(() => {
    callback.current = onRecovered
  })

  useEffect(() => subscribeBackendRecovery(() => callback.current()), [])
}

/**
 * A number that changes when the backend comes back. As an effect dependency it
 * reopens an EventSource, which a browser closes for good on an error answer.
 */
export function useBackendEpoch(): number {
  return useSyncExternalStore(subscribeBackendRecovery, backendEpoch, () => 0)
}
