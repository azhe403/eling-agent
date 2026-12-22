"use client"

import { useCallback, useEffect, useState } from "react"

import { useDbApprovalStream } from "@/hooks/use-db-approval-stream"
import { apiFetch } from "@/lib/api"

/**
 * How many agent requests wait for a decision in Apiker, for the sidebar
 * badge. The count comes from the REST snapshot; the shared dashboard
 * stream says when to re-read it, so the badge has no timer of its own.
 */
export function useApikerPendingCount(): number {
  const [count, setCount] = useState(0)

  const read = useCallback(async () => {
    try {
      const pending = await apiFetch<unknown[]>("/api/apiker/approvals")
      setCount(Array.isArray(pending) ? pending.length : 0)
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
