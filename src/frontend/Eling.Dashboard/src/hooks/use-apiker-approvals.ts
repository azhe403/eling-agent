"use client"

import { useEffect, useState } from "react"

import { apiFetch } from "@/lib/api"

/**
 * How many agent requests wait for a decision in Apiker. Polled rather than
 * streamed: this runs on every dashboard page, and browsers allow only a few
 * open streams per address.
 */
export function useApikerPendingCount(intervalMs = 4000): number {
  const [count, setCount] = useState(0)

  useEffect(() => {
    let live = true
    const read = async () => {
      try {
        const pending = await apiFetch<unknown[]>("/api/apiker/approvals")
        if (live) setCount(Array.isArray(pending) ? pending.length : 0)
      } catch {
        if (live) setCount(0)
      }
    }
    void read()
    const timer = setInterval(() => { if (!document.hidden) void read() }, intervalMs)
    return () => {
      live = false
      clearInterval(timer)
    }
  }, [intervalMs])

  return count
}
