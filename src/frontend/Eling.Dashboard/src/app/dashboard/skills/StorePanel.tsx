"use client"

import { useCallback, useEffect, useState } from "react"
import { Loader2, Plus, RefreshCcw, Store, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { apiFetch, ApiError } from "@/lib/api"
import type { SkillStoreRepository } from "@/lib/types"

type StoreSyncReport = {
  refreshed: number
  failed: number
  errors: string[]
}

/**
 * The skill store: the configured remote repositories (add, remove, enable)
 * and the explicit sync that fetches them. Search never triggers network
 * access; sync does.
 */
export function StorePanel() {
  const [repositories, setRepositories] = useState<SkillStoreRepository[]>([])
  const [loading, setLoading] = useState(true)
  const [syncing, setSyncing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [keyDraft, setKeyDraft] = useState("")
  const [urlDraft, setUrlDraft] = useState("")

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

  const addRepository = useCallback(async () => {
    const key = keyDraft.trim()
    const url = urlDraft.trim()
    if (!key || !url) {
      return
    }

    setBusy(true)
    try {
      await apiFetch<SkillStoreRepository>("/api/skills/store/repositories", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ key, url }),
      })
      setKeyDraft("")
      setUrlDraft("")
      await load()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Failed to add the repository.")
    } finally {
      setBusy(false)
    }
  }, [keyDraft, urlDraft, load])

  const toggleRepository = useCallback(
    async (repository: SkillStoreRepository) => {
      try {
        await apiFetch<SkillStoreRepository>(
          `/api/skills/store/repositories/${encodeURIComponent(repository.key)}`,
          {
            method: "PUT",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ ...repository, enabled: !repository.enabled }),
          },
        )
        await load()
      } catch (e) {
        setError(e instanceof ApiError ? e.message : "Failed to update the repository.")
      }
    },
    [load],
  )

  const removeRepository = useCallback(
    async (repositoryKey: string) => {
      try {
        await apiFetch<void>(`/api/skills/store/repositories/${encodeURIComponent(repositoryKey)}`, {
          method: "DELETE",
        })
        await load()
      } catch (e) {
        setError(e instanceof ApiError ? e.message : "Failed to remove the repository.")
      }
    },
    [load],
  )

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
          No repositories configured. Add one below to search skills from the repository.
        </p>
      ) : (
        <ul className="mt-2 grid gap-1.5">
          {repositories.map((repo) => (
            <li
              key={repo.key}
              className="flex items-center justify-between gap-2 rounded-md bg-secondary px-2 py-1 text-xs text-secondary-foreground"
            >
              <button
                type="button"
                onClick={() => void toggleRepository(repo)}
                aria-pressed={repo.enabled}
                aria-label={`Toggle ${repo.key}`}
                className="flex items-center gap-1.5 text-left"
              >
                <span className={repo.enabled ? "" : "text-muted-foreground line-through"}>
                  {repo.key}
                </span>
                {!repo.enabled && <span className="text-muted-foreground">(disabled)</span>}
              </button>
              <button
                type="button"
                onClick={() => void removeRepository(repo.key)}
                aria-label={`Remove ${repo.key}`}
                className="text-muted-foreground hover:text-destructive"
              >
                <Trash2 className="size-3.5" />
              </button>
            </li>
          ))}
        </ul>
      )}

      <div className="mt-2 flex flex-wrap items-center gap-1.5">
        <Input
          aria-label="Repository key"
          placeholder="key (e.g. official)"
          value={keyDraft}
          onChange={(e) => setKeyDraft(e.target.value)}
          className="h-8 w-40 text-xs"
        />
        <Input
          aria-label="Repository URL"
          placeholder="https://github.com/org/skills.git"
          value={urlDraft}
          onChange={(e) => setUrlDraft(e.target.value)}
          className="h-8 min-w-48 flex-1 text-xs"
        />
        <Button
          size="sm"
          variant="outline"
          onClick={() => void addRepository()}
          disabled={busy || !keyDraft.trim() || !urlDraft.trim()}
        >
          <Plus className="size-4" />
          Add repository
        </Button>
      </div>

      {notice && <p className="mt-2 text-xs text-emerald-600 dark:text-emerald-400">{notice}</p>}
      {error && <p className="mt-2 whitespace-pre-line text-xs text-destructive">{error}</p>}
    </section>
  )
}
