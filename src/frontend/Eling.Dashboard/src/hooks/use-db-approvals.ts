"use client"

import { useCallback, useEffect, useState } from "react"

import { useDbApprovalStream } from "@/hooks/use-db-approval-stream"
import { apiFetch } from "@/lib/api"

/**
 * How many tool calls wait for a decision, for the sidebar badge. The count
 * itself still comes from the REST snapshot; the dashboard stream says when to
 * re-read it (with a slow poll as its fallback), so the badge is up to date
 * without its own timer.
 */
export function useDbApprovalPendingCount(): number {
  const [count, setCount] = useState(0)

  const read = useCallback(async () => {
    try {
      const snapshot = await apiFetch<{ requests?: unknown[] }>("/api/db-approvals")
      setCount(Array.isArray(snapshot.requests) ? snapshot.requests.length : 0)
    } catch {
      setCount(0)
    }
  }, [])

  // Deferred one tick so the effect body does not set state synchronously.
  useEffect(() => {
    const first = setTimeout(() => void read(), 0)
    return () => clearTimeout(first)
  }, [read])

  useDbApprovalStream(() => void read())

  return count
}
