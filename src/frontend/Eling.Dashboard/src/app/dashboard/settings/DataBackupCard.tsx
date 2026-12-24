"use client"

import { useCallback, useEffect, useMemo, useState } from "react"
import {
  AlertCircle,
  Check,
  CheckCircle2,
  Copy,
  Download,
  History,
  Loader2,
  RefreshCw,
  Upload,
} from "lucide-react"

import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Switch } from "@/components/ui/switch"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { apiFetch } from "@/lib/api"
import { copyText } from "@/lib/clipboard"

interface DataBackupSettingsView {
  remoteUrl: string
  hasToken: boolean
  tokenFromEnvironment: boolean
  enabled: boolean
  debounceSeconds: number
  mirrorDirectory: string
  isConfigured: boolean
}

interface GitCommitInfo {
  hash: string
  subject: string
  author: string
  committedAt: string
}

interface DataBackupRunStatus {
  lastSyncAt: string | null
  lastSucceeded: boolean | null
  lastError: string | null
  lastHeadHash: string | null
}

interface DataBackupStatus {
  settings: DataBackupSettingsView
  lastRun: DataBackupRunStatus
  commits: GitCommitInfo[]
}

interface BackupDeletion {
  kind: string
  existing: number
  deleted: number
}

interface DataBackupSyncReport {
  ok: boolean
  changed: boolean
  written: number
  deleted: number
  counts: Record<string, number>
  headHash: string | null
  error: string | null
  pendingDeletions: BackupDeletion[] | null
}

interface RestoreConflict {
  kind: string
  id: string
  label: string
}

interface DataBackupRestoreReport {
  ok: boolean
  error: string | null
  imported: Record<string, number>
  pruned: Record<string, number>
  conflicts: RestoreConflict[]
  errors: string[]
  identical: number
}

type Message = { type: "success" | "error"; text: string }

const sum = (counts: Record<string, number> | undefined): number =>
  Object.values(counts ?? {}).reduce((total, value) => total + value, 0)

const describeError = (error: unknown): string =>
  error instanceof Error ? error.message : "Request failed."

const formatTime = (iso: string | null): string =>
  iso ? new Date(iso).toLocaleString() : "Never"

const kindLabel = (kind: string): string => kind.replace("apiker-", "").replace("memory", "memory")

export function DataBackupCard() {
  const [status, setStatus] = useState<DataBackupStatus | null>(null)
  const [commits, setCommits] = useState<GitCommitInfo[]>([])
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [syncing, setSyncing] = useState(false)
  const [restoring, setRestoring] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)

  const [remoteUrl, setRemoteUrl] = useState("")
  const [token, setToken] = useState("")
  const [debounceSeconds, setDebounceSeconds] = useState("30")
  const [enabled, setEnabled] = useState(true)

  const [logOpen, setLogOpen] = useState(false)
  const [restoreOpen, setRestoreOpen] = useState(false)
  const [prune, setPrune] = useState(false)
  const [pendingDeletions, setPendingDeletions] = useState<BackupDeletion[]>([])
  const [restoreReport, setRestoreReport] = useState<DataBackupRestoreReport | null>(null)
  const [mirrorCopied, setMirrorCopied] = useState(false)

  const settings = status?.settings
  const configured = settings?.isConfigured ?? false
  const mirrorDirectory = settings?.mirrorDirectory ?? ""

  const load = useCallback(async () => {
    try {
      const data = await apiFetch<DataBackupStatus>("/api/data-backup/status")
      setStatus(data)
      setCommits(data.commits)
      setRemoteUrl(data.settings.remoteUrl)
      setDebounceSeconds(String(data.settings.debounceSeconds))
      setEnabled(data.settings.enabled)
    } catch (error) {
      setMessage({ type: "error", text: describeError(error) })
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    const timer = setTimeout(() => {
      void load()
    }, 0)
    return () => clearTimeout(timer)
  }, [load])

  // Only a card that never loaded: a reload would overwrite what is being typed.
  useBackendRecovery(() => {
    if (status === null) void load()
  })

  useEffect(() => {
    if (message === null) return
    const timer = setTimeout(() => setMessage(null), 8000)
    return () => clearTimeout(timer)
  }, [message])

  const save = useCallback(async () => {
    setSaving(true)
    setMessage(null)
    try {
      await apiFetch("/api/data-backup/config", {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          remoteUrl,
          // An empty field keeps the stored secret; the server never sends it back.
          token: token.length > 0 ? token : null,
          enabled,
          debounceSeconds: Number(debounceSeconds) || 30,
        }),
      })
      setToken("")
      setMessage({ type: "success", text: "Backup settings saved." })
      await load()
    } catch (error) {
      setMessage({ type: "error", text: describeError(error) })
    } finally {
      setSaving(false)
    }
  }, [remoteUrl, token, enabled, debounceSeconds, load])

  const backupNow = useCallback(async (confirmDeletions = false) => {
    setSyncing(true)
    setMessage(null)
    try {
      const report = await apiFetch<DataBackupSyncReport>("/api/data-backup/backup", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ confirmDeletions }),
      })
      setPendingDeletions(report.pendingDeletions ?? [])
      if (report.ok) {
        setMessage({
          type: "success",
          text: report.changed
            ? `Backup pushed: ${report.written} file(s) written, ${report.deleted} removed.`
            : "Backup is already up to date; nothing to push.",
        })
      } else {
        setMessage({ type: "error", text: report.error ?? "Backup failed." })
      }
      await load()
    } catch (error) {
      setMessage({ type: "error", text: describeError(error) })
    } finally {
      setSyncing(false)
    }
  }, [load])

  const copyMirrorPath = useCallback(async () => {
    if (mirrorDirectory.length === 0) return
    if (await copyText(mirrorDirectory)) {
      setMirrorCopied(true)
      window.setTimeout(() => setMirrorCopied(false), 1500)
    }
  }, [mirrorDirectory])

  const openLog = useCallback(async () => {
    setLogOpen(true)
    try {
      const data = await apiFetch<GitCommitInfo[]>("/api/data-backup/log?limit=30")
      setCommits(data)
    } catch (error) {
      setMessage({ type: "error", text: describeError(error) })
    }
  }, [])

  const openRestore = useCallback(() => {
    setPrune(false)
    setRestoreReport(null)
    setRestoreOpen(true)
  }, [])

  const runRestore = useCallback(async () => {
    setRestoring(true)
    setMessage(null)
    try {
      const report = await apiFetch<DataBackupRestoreReport>("/api/data-backup/restore", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ prune, confirmPrune: prune }),
      })
      setRestoreReport(report)
      if (!report.ok) {
        setMessage({ type: "error", text: report.error ?? "Restore failed." })
      } else {
        setMessage({
          type: "success",
          text: `Restore finished: ${sum(report.imported)} imported, ${sum(report.pruned)} pruned, ${report.conflicts.length} conflict(s).`,
        })
      }
      await load()
    } catch (error) {
      setMessage({ type: "error", text: describeError(error) })
    } finally {
      setRestoring(false)
    }
  }, [prune, load])

  const lastRun = status?.lastRun
  const lastRunTone = useMemo(() => {
    if (!lastRun || lastRun.lastSucceeded === null) return "neutral"
    return lastRun.lastSucceeded ? "success" : "error"
  }, [lastRun])

  return (
    <>
      <Card>
        <CardHeader className="border-b">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex flex-col gap-1">
              <CardTitle className="text-base">Data backup</CardTitle>
              <CardDescription>
                Mirrors Apiker and global memories into a git repository and restores them by id.
              </CardDescription>
            </div>
            <span
              className={`rounded-full border px-2.5 py-0.5 text-[11px] font-medium ${
                !configured
                  ? "border-border bg-muted/40 text-muted-foreground"
                  : lastRunTone === "success"
                    ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-700 dark:text-emerald-300"
                    : lastRunTone === "error"
                      ? "border-destructive/40 bg-destructive/10 text-destructive"
                      : "border-border bg-muted/40 text-muted-foreground"
              }`}
            >
              {!configured ? "not configured" : lastRunTone === "error" ? "last sync failed" : lastRunTone === "success" ? "in sync" : "ready"}
            </span>
          </div>
        </CardHeader>

        <CardContent className="flex flex-col gap-4 pt-4">
          {message && (
            <div
              className={`flex items-start gap-2.5 rounded-lg border p-3 text-sm ${
                message.type === "success"
                  ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-700 dark:text-emerald-300"
                  : "border-destructive/50 bg-destructive/10 text-destructive"
              }`}
            >
              {message.type === "success" ? (
                <CheckCircle2 className="mt-0.5 size-4 shrink-0" />
              ) : (
                <AlertCircle className="mt-0.5 size-4 shrink-0" />
              )}
              <div className="min-w-0 flex-1 break-words">{message.text}</div>
            </div>
          )}

          <div className="grid gap-3 sm:grid-cols-2">
            <label className="flex flex-col gap-1.5 sm:col-span-2">
              <span className="text-xs font-medium text-muted-foreground">Remote repository (HTTPS)</span>
              <Input
                value={remoteUrl}
                onChange={(event) => setRemoteUrl(event.target.value)}
                placeholder="https://github.com/your-name/your-backup-repo.git"
                spellCheck={false}
                autoComplete="off"
              />
            </label>

            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-muted-foreground">Access token</span>
              <Input
                type="password"
                value={token}
                onChange={(event) => setToken(event.target.value)}
                placeholder={settings?.hasToken ? "Stored - leave blank to keep" : "Token with repo access"}
                autoComplete="new-password"
              />
            </label>

            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-muted-foreground">Debounce (seconds)</span>
              <Input
                type="number"
                min={5}
                max={600}
                value={debounceSeconds}
                onChange={(event) => setDebounceSeconds(event.target.value)}
              />
            </label>
          </div>

          <div className="flex flex-wrap items-center gap-3 rounded-lg border p-3">
            <Switch checked={enabled} onCheckedChange={(checked: boolean) => setEnabled(checked)} />
            <div className="flex min-w-0 flex-col">
              <span className="text-sm font-medium">Automatic backup</span>
              <span className="text-xs text-muted-foreground">
                After Apiker or global-memory changes, sync once the data has been quiet for the debounce window.
              </span>
            </div>
          </div>

          {settings?.tokenFromEnvironment && (
            <p className="text-xs text-muted-foreground">
              Using the token from <code className="bg-muted rounded px-1 py-0.5">ELING_DATA_BACKUP_TOKEN</code>;
              the stored value is ignored while it is set.
            </p>
          )}

          <div className="flex flex-col gap-1.5 rounded-lg bg-muted/50 p-3 text-xs text-muted-foreground">
            <div>
              <span className="font-medium text-foreground">Last sync: </span>
              {loading ? "…" : formatTime(lastRun?.lastSyncAt ?? null)}
            </div>
            <div className="flex min-w-0 items-center gap-1.5">
              <span className="shrink-0 font-medium text-foreground">Mirror</span>
              <code
                className="min-w-0 flex-1 truncate rounded bg-background/70 px-1.5 py-0.5 font-mono text-[11px]"
                title={mirrorDirectory}
              >
                {mirrorDirectory || "…"}
              </code>
              <Button
                size="icon-xs"
                variant="ghost"
                className="shrink-0"
                aria-label="Copy mirror path"
                title="Copy mirror path"
                disabled={mirrorDirectory.length === 0}
                onClick={() => void copyMirrorPath()}
              >
                {mirrorCopied ? <Check className="size-3" /> : <Copy className="size-3" />}
              </Button>
            </div>
            <div>
              <span className="font-medium text-foreground">Latest commit: </span>
              {commits[0] ? `${commits[0].subject} · ${new Date(commits[0].committedAt).toLocaleString()}` : "none yet"}
            </div>
            {lastRun?.lastError && (
              <div className="text-destructive">
                <span className="font-medium">Last error: </span>
                {lastRun.lastError}
              </div>
            )}
          </div>
        </CardContent>

        <CardFooter className="flex flex-wrap items-center gap-2 border-t">
          <Button size="sm" onClick={() => void save()} disabled={loading || saving}>
            {saving ? <Loader2 className="size-4 animate-spin" /> : <CheckCircle2 className="size-4" />}
            Save settings
          </Button>
          <Button size="sm" variant="outline" onClick={() => void backupNow()} disabled={!configured || syncing}>
            {syncing ? <Loader2 className="size-4 animate-spin" /> : <Upload className="size-4" />}
            Backup now
          </Button>
          <Button size="sm" variant="outline" onClick={openRestore} disabled={!configured}>
            <Download className="size-4" />
            Restore
          </Button>
          <Button size="sm" variant="outline" onClick={() => void openLog()}>
            <History className="size-4" />
            Log
          </Button>
          <Button size="sm" variant="ghost" onClick={() => void load()} disabled={loading}>
            <RefreshCw className={loading ? "size-4 animate-spin" : "size-4"} />
            Refresh
          </Button>
          <span className="ml-auto text-[11px] text-muted-foreground">
            Only Apiker and global memories; project memories never leave this machine.
          </span>
        </CardFooter>
      </Card>

      <Dialog open={logOpen} onOpenChange={setLogOpen}>
        <DialogContent className="max-h-[80vh] overflow-y-auto sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>Backup history</DialogTitle>
            <DialogDescription>The mirror&apos;s recent commits, newest first.</DialogDescription>
          </DialogHeader>
          {commits.length === 0 ? (
            <p className="text-sm text-muted-foreground">No commits yet.</p>
          ) : (
            <ul className="flex flex-col divide-y rounded-lg border">
              {commits.map((commit) => (
                <li key={commit.hash} className="flex flex-col gap-1 p-2.5">
                  <span className="text-sm">{commit.subject}</span>
                  <span className="text-[11px] text-muted-foreground">
                    <code className="bg-muted rounded px-1 py-0.5">{commit.hash.slice(0, 8)}</code>
                    {" · "}
                    {new Date(commit.committedAt).toLocaleString()}
                  </span>
                </li>
              ))}
            </ul>
          )}
          <DialogFooter>
            <Button size="sm" variant="outline" onClick={() => setLogOpen(false)}>
              Close
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={pendingDeletions.length > 0} onOpenChange={(open) => !open && setPendingDeletions([])}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>This backup would delete data</DialogTitle>
            <DialogDescription>
              The backup has items this machine does not. On a new machine, restore first. Nothing has been
              pushed.
            </DialogDescription>
          </DialogHeader>
          <ul className="flex flex-col gap-1 rounded-lg border p-3 text-sm">
            {pendingDeletions.map((item) => (
              <li key={item.kind}>
                {item.deleted} of {item.existing} {item.kind} would be deleted
              </li>
            ))}
          </ul>
          <DialogFooter>
            <Button size="sm" variant="destructive" onClick={() => void backupNow(true)} disabled={syncing}>
              {syncing ? <Loader2 className="size-4 animate-spin" /> : <Upload className="size-4" />}
              Delete them from the backup
            </Button>
            <Button
              size="sm"
              onClick={() => {
                setPendingDeletions([])
                openRestore()
              }}
              disabled={syncing}
            >
              <Download className="size-4" />
              Restore first
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={restoreOpen} onOpenChange={setRestoreOpen}>
        <DialogContent className="max-h-[80vh] overflow-y-auto sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>Restore from backup</DialogTitle>
            <DialogDescription>
              Fetches the latest backup from the remote and imports items the local store does not have, by id. Same-id items with different content are
              reported and the local value is kept.
            </DialogDescription>
          </DialogHeader>

          <label className="flex items-start gap-3 rounded-lg border border-destructive/40 bg-destructive/5 p-3">
            <Switch checked={prune} onCheckedChange={(checked: boolean) => setPrune(checked)} />
            <span className="flex flex-col gap-1">
              <span className="text-sm font-medium">Also delete local items missing from the backup (prune)</span>
              <span className="text-xs text-muted-foreground">
                Destructive: anything created after the last backup and not in the remote is removed.
              </span>
            </span>
          </label>

          {restoreReport && (
            <div className="flex flex-col gap-2 rounded-lg border p-3 text-xs">
              <span className="text-sm font-medium">Last restore</span>
              <span className="text-muted-foreground">
                {sum(restoreReport.imported)} imported · {sum(restoreReport.pruned)} pruned ·{" "}
                {restoreReport.identical} already identical
              </span>
              {Object.entries(restoreReport.imported)
                .filter(([, count]) => count > 0)
                .map(([kind, count]) => (
                  <span key={`imported-${kind}`}>
                    imported {count} {kindLabel(kind)}
                  </span>
                ))}
              {restoreReport.conflicts.map((conflict) => (
                <span key={`conflict-${conflict.kind}-${conflict.id}`} className="text-amber-600 dark:text-amber-400">
                  conflict ({kindLabel(conflict.kind)}): {conflict.label} - local value kept
                </span>
              ))}
              {restoreReport.errors.map((error) => (
                <span key={error} className="text-destructive">
                  {error}
                </span>
              ))}
            </div>
          )}

          <DialogFooter>
            <Button size="sm" variant="outline" onClick={() => setRestoreOpen(false)}>
              Close
            </Button>
            <Button size="sm" onClick={() => void runRestore()} disabled={restoring}>
              {restoring ? <Loader2 className="size-4 animate-spin" /> : <Download className="size-4" />}
              {prune ? "Restore and prune" : "Restore"}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  )
}
