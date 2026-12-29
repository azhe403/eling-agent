"use client"

import { openEventSource } from "@/lib/event-source"
import { useCallback, useEffect, useRef, useState } from "react"
import { useBackendEpoch, useBackendRecovery } from "@/hooks/use-backend-recovery"
import { apiFetch, ApiError } from "@/lib/api"

export interface SqlFileRow {
  id: string
  name: string
  sql: string
  connectionId: string | null
  database: string | null
  version: number
  updatedAt: string
  updatedBy: string
  /** "table" fixes the database to the table's; "new" shows the database picker. */
  source: "table" | "new"
}

export interface SqlFilePatch {
  name: string
  sql: string
  connectionId: string | null
  database: string | null
}

interface EnvelopeList {
  code?: string
  data?: SqlFileRow[]
}

const isList = (value: unknown): value is SqlFileRow[] => Array.isArray(value)

/** The REST + SSE surface for server-side SQL files. */
export function useSqlFiles(onRemote: (files: SqlFileRow[]) => void) {
  const [files, setFiles] = useState<SqlFileRow[]>([])
  const [loaded, setLoaded] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const remoteRef = useRef(onRemote)
  useEffect(() => { remoteRef.current = onRemote }, [onRemote])

  const load = useCallback(async () => {
    try {
      const data = await apiFetch<SqlFileRow[]>("/api/db/sql-files")
      setFiles(data)
      setError(null)
    } catch (e) {
      setError(e instanceof Error ? e.message : "failed to load SQL files")
    } finally {
      setLoaded(true)
    }
  }, [])

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- the initial fetch is this hook's loading path.
    void load()
  }, [load])

  useBackendRecovery(() => void load())

  const epoch = useBackendEpoch()
  useEffect(() => {
    if (typeof window === "undefined") return
    let source: EventSource | null = null
    try {
      source = openEventSource("/api/events/sql-files")
      source.onmessage = (event) => {
        if (event.data === "connected") return
        try {
          const parsed: unknown = JSON.parse(event.data)
          const list = isList(parsed) ? parsed : (parsed as EnvelopeList)?.data
          if (isList(list)) {
            setFiles(list)
            remoteRef.current(list)
          }
        } catch {
          // A keepalive or malformed frame must not break the stream.
        }
      }
    } catch {
      // SSE is a live refresh; REST still works when it is unavailable.
    }
    return () => source?.close()
  }, [epoch])

  const create = useCallback(async (patch: SqlFilePatch): Promise<SqlFileRow> => {
    const created = await apiFetch<SqlFileRow>("/api/db/sql-files", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ...patch, expectedVersion: null }),
    })
    setFiles((prev) => [...prev, created])
    return created
  }, [])

  const save = useCallback(async (row: SqlFileRow, patch: SqlFilePatch): Promise<SqlFileRow> => {
    const saved = await apiFetch<SqlFileRow>("/api/db/sql-files/" + encodeURIComponent(row.id), {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ...patch, expectedVersion: row.version }),
    })
    setFiles((prev) => prev.map((f) => (f.id === saved.id ? saved : f)))
    return saved
  }, [])

  const remove = useCallback(async (id: string) => {
    await apiFetch<void>("/api/db/sql-files/" + encodeURIComponent(id), { method: "DELETE" })
    setFiles((prev) => prev.filter((f) => f.id !== id))
  }, [])

  return { files, loaded, error, load, create, save, remove, isConflict: (e: unknown) => e instanceof ApiError && e.status === 409 }
}
