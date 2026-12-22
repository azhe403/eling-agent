"use client"

import { useCallback, useEffect, useState } from "react"
import { Copy, ExternalLink, Loader2, Pencil, Plus, RefreshCcw, Store, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Switch } from "@/components/ui/switch"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { apiFetch, ApiError } from "@/lib/api"
import type { SkillStoreRepository } from "@/lib/types"

type StoreSyncReport = {
  refreshed: number
  failed: number
  errors: string[]
}

export type InstalledStoreSkill = {
  name: string
  repoKey: string
  installedCommit: string
  currentCommit: string | null
  updateAvailable: boolean
}

/**
 * The key suggested for a repository URL: hostname plus path, scheme
 * stripped, minus ".git", kebab-cased
 * (https://github.com/org/anti-slop.git -> github-com-org-anti-slop).
 * Keeping the host makes same-named repos on different hosts distinct.
 */
function deriveRepositoryKey(url: string): string {
  const trimmed = url.trim().replace(/\/+$/, "")
  if (!trimmed) {
    return ""
  }

  return trimmed
    .replace(/^[a-z][a-z0-9+.-]*:\/\//i, "")
    .replace(/\.git$/i, "")
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "")
    .slice(0, 128)
}

/** A URL without a trailing ".git" or slashes, lower-cased, so two spellings compare equal. */
function normalizeRepositoryUrl(url: string): string {
  return url.trim().replace(/\/+$/, "").replace(/\.git$/i, "").replace(/\/+$/, "").toLowerCase()
}

/**
 * Repository management: the configured remote skill repositories (add,
 * remove, enable) and the explicit sync that fetches them. Search never
 * triggers network access; sync does.
 */
export function StoreRepositoriesPanel() {
  const [repositories, setRepositories] = useState<SkillStoreRepository[]>([])
  const [loading, setLoading] = useState(true)
  const [syncing, setSyncing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [urlDraft, setUrlDraft] = useState("")
  const [editingKey, setEditingKey] = useState<string | null>(null)
  const [editUrl, setEditUrl] = useState("")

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

  useBackendRecovery(() => void load())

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
    const url = urlDraft.trim()
    // The key is never typed: it is derived from the URL, so two repositories
    // with the same last segment but different hosts stay distinct.
    const key = deriveRepositoryKey(url)
    if (!key || !url) {
      return
    }

    // Already configured: say so now, before any request or clone.
    const existing = repositories.find(
      (repository) =>
        repository.key.toLowerCase() === key ||
        normalizeRepositoryUrl(repository.url) === normalizeRepositoryUrl(url),
    )
    if (existing) {
      setNotice(null)
      setError(`This repository is already added as '${existing.key}'.`)
      return
    }

    setBusy(true)
    try {
      await apiFetch<SkillStoreRepository>("/api/skills/store/repositories", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ key, url }),
      })
      setUrlDraft("")
      await load()
    } catch (e) {
      // A slow clone can outlive the HTTP request while the server still saves
      // the repository, so check the stored list before reporting a failure.
      const saved = await apiFetch<SkillStoreRepository[]>("/api/skills/store/repositories").catch(
        () => null,
      )
      if (saved?.some((repository) => repository.key.toLowerCase() === key)) {
        setUrlDraft("")
        setError(null)
        setNotice(`Added ${key}; the clone took longer than the request.`)
        await load()
      } else {
        setError(e instanceof ApiError ? e.message : "Failed to add the repository.")
      }
    } finally {
      setBusy(false)
    }
  }, [urlDraft, repositories, load])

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

  const toggleAutoSync = useCallback(
    async (repository: SkillStoreRepository) => {
      try {
        await apiFetch<SkillStoreRepository>(
          `/api/skills/store/repositories/${encodeURIComponent(repository.key)}`,
          {
            method: "PUT",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ ...repository, autoSync: !repository.autoSync }),
          },
        )
        await load()
      } catch (e) {
        setError(e instanceof ApiError ? e.message : "Failed to update the repository.")
      }
    },
    [load],
  )

  const startEdit = (repository: SkillStoreRepository) => {
    setEditingKey(repository.key)
    setEditUrl(repository.url)
  }

  const saveEdit = useCallback(async () => {
    const current = repositories.find((r) => r.key === editingKey)
    if (!current) {
      return
    }

    try {
      await apiFetch<SkillStoreRepository>(
        `/api/skills/store/repositories/${encodeURIComponent(current.key)}`,
        {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ ...current, url: editUrl.trim() }),
        },
      )
      setEditingKey(null)
      await load()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Failed to update the repository.")
    }
  }, [repositories, editingKey, editUrl, load])

  const copyUrl = useCallback(async (repository: SkillStoreRepository) => {
    try {
      await navigator.clipboard.writeText(repository.url)
      setNotice(`Copied ${repository.key}'s URL.`)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not copy to the clipboard.")
    }
  }, [])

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

      <div className="mt-2 flex flex-col gap-1.5">
        <div className="flex items-center gap-1.5">
          <Input
            aria-label="Repository URL"
            placeholder="https://github.com/org/skills.git"
            value={urlDraft}
            onChange={(e) => setUrlDraft(e.target.value)}
            disabled={busy}
            className="h-8 min-w-0 flex-1 text-xs"
          />
          <Button
            size="sm"
            variant="outline"
            onClick={() => void addRepository()}
            disabled={busy || !urlDraft.trim()}
          >
            {busy ? (
              <Loader2 className="size-4 animate-spin" />
            ) : (
              <Plus className="size-4" />
            )}
            Add repository
          </Button>
        </div>
        {/* Next to the field that caused it: a message under the card grid is out of sight. */}
        {notice && <p className="text-xs text-emerald-600 dark:text-emerald-400">{notice}</p>}
        {error && <p className="whitespace-pre-line text-xs text-destructive">{error}</p>}
      </div>

      {loading ? (
        <p className="mt-2 text-xs text-muted-foreground">Loading repositories…</p>
      ) : repositories.length === 0 ? (
        <p className="mt-2 text-xs text-muted-foreground">
          No repositories configured. Add one above to search skills from the repository.
        </p>
      ) : (
        <ul className="mt-2 grid max-h-[calc(100dvh-17rem)] gap-2 overflow-y-auto overscroll-contain pr-1 sm:grid-cols-2 xl:grid-cols-3">
          {repositories.map((repo) => (
            <li
              key={repo.key}
              className="flex min-w-0 flex-col gap-2 rounded-lg border bg-background p-3 text-xs"
            >
              <div className="flex min-w-0 items-center gap-2">
                <Switch
                  size="sm"
                  checked={repo.enabled}
                  onCheckedChange={() => void toggleRepository(repo)}
                  aria-label={`Enable ${repo.key}`}
                />
                <span
                  className={
                    repo.enabled
                      ? "min-w-0 truncate text-sm font-medium"
                      : "min-w-0 truncate text-sm font-medium text-muted-foreground line-through"
                  }
                  title={repo.key}
                >
                  {repo.key}
                </span>
                {/^https?:\/\//i.test(repo.url) && (
                  <a
                    href={repo.url}
                    target="_blank"
                    rel="noreferrer"
                    aria-label={`Open ${repo.key} in a new tab`}
                    title={`Open ${repo.url}`}
                    className="ml-auto shrink-0 rounded-md p-1 text-muted-foreground hover:bg-muted hover:text-foreground"
                  >
                    <ExternalLink className="size-3.5" />
                  </a>
                )}
              </div>

              {editingKey === repo.key ? (
                <div className="flex min-w-0 items-center gap-1.5">
                  <Input
                    aria-label={`Repository URL for ${repo.key}`}
                    value={editUrl}
                    onChange={(e) => setEditUrl(e.target.value)}
                    className="h-7 min-w-0 flex-1 text-xs"
                  />
                  <Button size="sm" variant="outline" onClick={() => void saveEdit()}>
                    Save
                  </Button>
                  <Button size="sm" variant="ghost" onClick={() => setEditingKey(null)}>
                    Cancel
                  </Button>
                </div>
              ) : (
                <>
                  <button
                    type="button"
                    onClick={() => startEdit(repo)}
                    aria-label={`Edit the URL of ${repo.key}`}
                    title={`${repo.url}\nClick to edit the URL`}
                    className="min-w-0 truncate text-left text-muted-foreground hover:text-foreground hover:underline"
                  >
                    {repo.url}
                  </button>
                  <div className="mt-auto flex items-center justify-between gap-2 border-t pt-2">
                    <button
                      type="button"
                      onClick={() => void toggleAutoSync(repo)}
                      aria-pressed={repo.autoSync === true}
                      aria-label={`Toggle auto sync for ${repo.key}`}
                      title="Auto sync: fetch this repository periodically in the background"
                      className={
                        repo.autoSync
                          ? "rounded bg-emerald-500/10 px-1.5 py-0.5 text-emerald-600 dark:text-emerald-400"
                          : "rounded px-1.5 py-0.5 text-muted-foreground hover:text-foreground"
                      }
                    >
                      auto
                    </button>
                    <span className="flex shrink-0 items-center gap-2">
                      <button
                        type="button"
                        onClick={() => startEdit(repo)}
                        aria-label={`Edit ${repo.key}`}
                        className="text-muted-foreground hover:text-foreground"
                      >
                        <Pencil className="size-3.5" />
                      </button>
                      <button
                        type="button"
                        onClick={() => void copyUrl(repo)}
                        aria-label={`Copy ${repo.key} URL`}
                        className="text-muted-foreground hover:text-foreground"
                      >
                        <Copy className="size-3.5" />
                      </button>
                      <button
                        type="button"
                        onClick={() => void removeRepository(repo.key)}
                        aria-label={`Remove ${repo.key}`}
                        className="text-muted-foreground hover:text-destructive"
                      >
                        <Trash2 className="size-3.5" />
                      </button>
                    </span>
                  </div>
                </>
              )}
            </li>
          ))}
        </ul>
      )}

    </section>
  )
}

/**
 * Updates: the skills installed from the store. Update appears when the
 * repository's HEAD moved past the installed commit; uninstall moves the copy
 * to the catalog trash (restorable).
 */
export function StoreInstalledPanel() {
  const [installed, setInstalled] = useState<InstalledStoreSkill[]>([])
  const [checking, setChecking] = useState(false)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      setInstalled(await apiFetch<InstalledStoreSkill[]>("/api/skills/store/installed"))
      setError(null)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Failed to load installed store skills.")
    } finally {
      setLoading(false)
    }
  }, [])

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

  useBackendRecovery(() => void load())

  // The pending flag compares against the local clone, so fetch the
  // repositories first; otherwise a new upstream commit stays invisible.
  const checkForUpdates = useCallback(async () => {
    setChecking(true)
    setNotice(null)
    try {
      const report = await apiFetch<StoreSyncReport>("/api/skills/store/refresh", { method: "POST" })
      setError(report.errors.length > 0 ? report.errors.join(" \u00B7 ") : null)
      await load()
    } catch (e) {
      setError(e instanceof ApiError ? e.message : "Failed to check for updates.")
    } finally {
      setChecking(false)
    }
  }, [load])

  const updateSkill = useCallback(
    async (name: string) => {
      try {
        await apiFetch<unknown>(`/api/skills/store/installed/${encodeURIComponent(name)}/update`, {
          method: "POST",
        })
        setNotice(`Updated ${name} from the store.`)
        await load()
      } catch (e) {
        setError(e instanceof ApiError ? e.message : "Failed to update the skill.")
      }
    },
    [load],
  )

  const uninstallSkill = useCallback(
    async (name: string) => {
      try {
        await apiFetch<void>(`/api/skills/store/installed/${encodeURIComponent(name)}`, {
          method: "DELETE",
        })
        setNotice(`Uninstalled ${name} (moved to the catalog trash).`)
        await load()
      } catch (e) {
        setError(e instanceof ApiError ? e.message : "Failed to uninstall the skill.")
      }
    },
    [load],
  )

  // Only pending updates are listed: an up-to-date copy has nothing to do
  // here (it is still visible and uninstallable from the Local view). The
  // header keeps the count so an empty list reads as "all good".
  const pending = installed.filter((item) => item.updateAvailable)

  return (
    <section className="rounded-xl border bg-card p-4" aria-label="Store updates">
      <div className="flex flex-wrap items-center gap-2 text-sm font-medium">
        <RefreshCcw className="size-4" />
        Installed from the store
        {installed.length > 0 && (
          <span className="text-[11px] font-normal text-muted-foreground">
            {pending.length > 0
              ? `${pending.length} update${pending.length === 1 ? "" : "s"} available`
              : "all up to date"}
          </span>
        )}
        <button
          type="button"
          onClick={() => void checkForUpdates()}
          disabled={checking}
          className="ml-auto inline-flex items-center gap-1 rounded-md border px-2 py-0.5 text-xs font-normal text-muted-foreground hover:text-foreground disabled:opacity-50"
        >
          <RefreshCcw className={checking ? "size-3 animate-spin" : "size-3"} />
          {checking ? "Checking…" : "Check for updates"}
        </button>
      </div>

      {loading ? (
        <p className="mt-2 text-xs text-muted-foreground">Loading installed skills…</p>
      ) : installed.length === 0 ? (
        <p className="mt-2 text-xs text-muted-foreground">
          Nothing installed yet. Install a skill from the Store view.
        </p>
      ) : pending.length === 0 ? (
        <p className="mt-2 text-xs text-muted-foreground">
          Every installed store skill is up to date. Manage copies from the Local view.
        </p>
      ) : (
        <ul className="mt-2 grid gap-2 sm:grid-cols-2 xl:grid-cols-3">
          {pending.map((item) => (
            <li
              key={item.name}
              className="flex min-w-0 flex-col gap-2 rounded-lg border bg-background p-3 text-xs"
            >
              <div className="flex min-w-0 items-center gap-2">
                <span className="min-w-0 truncate text-sm font-medium" title={item.name}>
                  {item.name}
                </span>
                <span className="ml-auto shrink-0 rounded bg-amber-500/10 px-1.5 py-0.5 text-amber-600 dark:text-amber-400">
                  update
                </span>
              </div>
              <span className="min-w-0 truncate text-muted-foreground" title={item.repoKey}>
                {item.repoKey}
              </span>
              <span className="font-mono text-muted-foreground">
                {item.installedCommit.slice(0, 7)}
                {item.currentCommit ? ` → ${item.currentCommit.slice(0, 7)}` : ""}
              </span>
              <div className="mt-auto flex items-center justify-end gap-2 border-t pt-2">
                <Button
                  size="sm"
                  variant="outline"
                  onClick={() => void updateSkill(item.name)}
                  aria-label={`Update ${item.name}`}
                >
                  <RefreshCcw className="size-3.5" />
                  Update
                </Button>
                <Button
                  size="sm"
                  variant="ghost"
                  onClick={() => void uninstallSkill(item.name)}
                  aria-label={`Uninstall ${item.name}`}
                  className="text-muted-foreground hover:text-destructive"
                >
                  <Trash2 className="size-3.5" />
                  Uninstall
                </Button>
              </div>
            </li>
          ))}
        </ul>
      )}

      {notice && <p className="mt-2 text-xs text-emerald-600 dark:text-emerald-400">{notice}</p>}
      {error && <p className="mt-2 whitespace-pre-line text-xs text-destructive">{error}</p>}
    </section>
  )
}
