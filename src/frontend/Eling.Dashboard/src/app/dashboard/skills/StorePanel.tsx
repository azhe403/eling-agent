"use client"

import { useCallback, useEffect, useState } from "react"
import { Loader2, RefreshCcw, Store } from "lucide-react"

import { Button } from "@/components/ui/button"
import { apiFetch, ApiError } from "@/lib/api"
import type { SkillStoreRepository } from "@/lib/types"

type StoreSyncReport = {
  refreshed: number
  failed: number
  errors: string[]
}

/**
 * The skill store: the configured remote repositories and the explicit sync
 * that fetches them. Search never triggers network access; sync does.
 */
export function StorePanel() {
  const [repositories, setRepositories] = useState<SkillStoreRepository[]>([])
  const [loading, setLoading] = useState(true)
  const [syncing, setSyncing] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      setRepositories(await apiFetch<SkillStoreRepository[]>("/api/skills/store/repositories"))
      setError(null)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Failed to load store repositories.")
    } finally {
      setLoading(false)
    }
  }, [])

  // Every revalidation goes through one local async runner (the Memories
  // page pattern): the effect body itself touches no setState synchronously.
  useEffect(() => {
    let isMounted = true
    const fetchAll = async () => {
      if (isMounted) await load()
    }
    void fetchAll()
    return () => {
      isMounted = false
    }
  }, [load])

  const sync = useCallback(async () => {
    setSyncing(true)
    try {
      const report = await apiFetch<StoreSyncReport>("/api/skills/store/refresh", { method: "POST" })
      setNotice(
        `Synced ${report.refreshed} repository(ies)${report.failed ? ` \u2014 ${report.failed} failed` : ""}.`,
      )
      setError(report.errors.length > 0 ? report.errors.join(" \u00B7 ") : null)
      await load()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Store sync failed.")
    } finally {
      setSyncing(false)
    }
  }, [load])

  return (
    <section className="rounded-xl border bg-card p-4" aria-label="Skill store">
      <div className="flex items-center justify-between gap-2">
        <div className="flex items-center gap-2 text-sm font-medium">
          <Store className="size-4" />
          Skill store
          {repositories.length > 0 && (
            <span className="text-xs font-normal text-muted-foreground">
              ({repositories.length} repository)
            </span>
          )}
        </div>
        <Button size="sm" variant="outline" onClick={() => void sync()} disabled={syncing || loading}>
          {syncing ? <Loader2 className="size-4 animate-spin" /> : <RefreshCcw className="size-4" />}
          Sync
        </Button>
      </div>

      {loading ? (
        <p className="mt-2 text-xs text-muted-foreground">Loading repositories…</p>
      ) : repositories.length === 0 ? (
        <p className="mt-2 text-xs text-muted-foreground">
          No repositories configured. Add one in the dashboard’s store settings to search skills from
          the repository.
        </p>
      ) : (
        <ul className="mt-2 flex flex-wrap gap-1.5">
          {repositories.map((repo) => (
            <li
              key={repo.key}
              className="rounded-md bg-secondary px-2 py-0.5 text-xs text-secondary-foreground"
            >
              {repo.key}
              {!repo.enabled && <span className="ml-1 text-muted-foreground">(disabled)</span>}
            </li>
          ))}
        </ul>
      )}

      {notice && <p className="mt-2 text-xs text-emerald-600 dark:text-emerald-400">{notice}</p>}
      {error && <p className="mt-2 whitespace-pre-line text-xs text-destructive">{error}</p>}
    </section>
  )
}
