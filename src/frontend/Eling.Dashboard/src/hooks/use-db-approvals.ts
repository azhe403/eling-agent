"use client"

import { useEffect, useState } from "react"

import { apiFetch } from "@/lib/api"

/**
 * How many tool calls wait for a decision, for the sidebar badge. Polled
 * like the Apiker count: the sidebar is on every dashboard page and
 * browsers allow only a few open streams per address.
 */
export function useDbApprovalPendingCount(intervalMs = 4000): number {
  const [count, setCount] = useState(0)

  useEffect(() => {
    let live = true
    const read = async () => {
      try {
        const snapshot = await apiFetch<{ requests?: unknown[] }>("/api/db-approvals")
        if (live) setCount(Array.isArray(snapshot.requests) ? snapshot.requests.length : 0)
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
