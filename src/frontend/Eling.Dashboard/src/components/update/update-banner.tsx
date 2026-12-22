"use client"

import { useCallback, useEffect, useState } from "react"
import {
  AlertTriangle,
  CheckCircle2,
  Download,
  Loader2,
  RefreshCw,
  RotateCcw,
} from "lucide-react"

import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { ApiError, apiFetch } from "@/lib/api"
import { cn } from "@/lib/utils"

export interface UpdateInstallResult {
  status: string
  currentVersion: string
  installedVersion: string
  latestVersion: string | null
  updateAvailable: boolean
  restartRequired: boolean
  releaseUrl: string | null
  assetName: string | null
  installDirectory: string
  appliedAt: string | null
  message: string
  nextStep: string | null
}

export interface UpdateInstallState {
  phase: string
  percent: number
  message: string | null
  running: boolean
  result: UpdateInstallResult | null
  updatedAt: string
}

export interface UpdateLastRecord {
  fromVersion: string
  toVersion: string
  installedVersion: string
  appliedAt: string
  status: string
}

export interface UpdateStatusView {
  currentVersion: string
  latestVersion: string | null
  updateAvailable: boolean
  releaseUrl: string | null
  releaseNotes: string | null
  checkedAt: string
  channel: string
  installedVersion: string | null
  restartRequired: boolean
  installSupported: boolean
  lastUpdate: UpdateLastRecord | null
  install: UpdateInstallState | null
}

const PHASE_LABEL: Record<string, string> = {
  checking: "Checking the release…",
  downloading: "Downloading…",
  verifying: "Verifying the download…",
  staging: "Unpacking…",
  applying: "Installing…",
}

/**
 * Dashboard-wide update strip: installed versus latest version, an Install
 * button that confirms first and then runs the backend's self-update, live
 * progress while it runs, and the outcome (including the restart it still
 * needs). It renders nothing when there is nothing to say.
 *
 * The install itself happens in the backend: this component only starts it and
 * polls, so the swap survives this page closing.
 */
export function UpdateBanner({ pollIntervalMs = 1000 }: { pollIntervalMs?: number }) {
  const [status, setStatus] = useState<UpdateStatusView | null>(null)
  const [install, setInstall] = useState<UpdateInstallState | null>(null)
  const [checking, setChecking] = useState(false)
  const [confirmOpen, setConfirmOpen] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const absorb = useCallback((next: UpdateStatusView) => {
    setStatus(next)
    setInstall(next.install ?? null)
  }, [])

  const load = useCallback(async () => {
    try {
      absorb(await apiFetch<UpdateStatusView>("/api/update/status"))
      setError(null)
    } catch (e) {
      // A hidden banner is fine before the backend is reachable; the manual
      // Check button is where a real error belongs.
      setError(e instanceof Error ? e.message : "Failed to load the update status.")
    }
  }, [absorb])

  useEffect(() => {
    const timer = setTimeout(() => {
      void load()
    }, 0)
    return () => clearTimeout(timer)
  }, [load])

  useBackendRecovery(() => void load())

  // Poll only while an install runs; the backend owns the work, this is just
  // the window into it.
  useEffect(() => {
    if (!install?.running) return
    const timer = setTimeout(async () => {
      try {
        const next = await apiFetch<UpdateInstallState>("/api/update/install-status")
        setInstall(next)
        if (!next.running) void load()
      } catch (e) {
        setError(e instanceof Error ? e.message : "Lost track of the install.")
      }
    }, pollIntervalMs)
    return () => clearTimeout(timer)
  }, [install, pollIntervalMs, load])

  const checkNow = useCallback(async () => {
    setChecking(true)
    setError(null)
    try {
      absorb(await apiFetch<UpdateStatusView>("/api/update/check", { method: "POST" }))
    } catch (e) {
      setError(e instanceof Error ? e.message : "The update check failed.")
    } finally {
      setChecking(false)
    }
  }, [absorb])

  const startInstall = useCallback(async () => {
    setConfirmOpen(false)
    setError(null)
    try {
      const started = await apiFetch<UpdateInstallState>("/api/update/install", { method: "POST" })
      setInstall(started)
    } catch (e) {
      // 409 means another run already owns the slot: attach to it instead of
      // reporting a failure.
      if (e instanceof ApiError && e.status === 409) {
        setInstall((current) =>
          current ?? {
            phase: "checking",
            percent: 0,
            message: "An update is already running.",
            running: true,
            result: null,
            updatedAt: new Date().toISOString(),
          }
        )
        return
      }

      setError(e instanceof Error ? e.message : "The install could not be started.")
    }
  }, [])

  const updateAvailable = status?.updateAvailable === true
  const restartRequired = status?.restartRequired === true
  const running = install?.running === true
  const failed = install?.phase === "failed" || install?.result?.status === "failed"
  const finished = install?.result !== null && install?.result !== undefined && !running
  const visible = updateAvailable || restartRequired || running || failed

  if (!visible) {
    return null
  }

  const installed = status?.installedVersion ?? status?.currentVersion ?? "unknown"
  const latest = status?.latestVersion ?? install?.result?.latestVersion ?? "unknown"
  const percent = Math.max(0, Math.min(100, install?.percent ?? 0))
  const phaseLabel = install?.message
    ?? (install ? PHASE_LABEL[install.phase] : null)
    ?? (running ? "Installing…" : null)

  return (
    <div
      role="status"
      aria-live="polite"
      className={cn(
        "flex flex-col gap-2 border-b px-4 py-2 text-sm",
        failed
          ? "border-destructive/40 bg-destructive/10"
          : restartRequired && !updateAvailable
            ? "border-emerald-500/30 bg-emerald-500/10"
            : "border-amber-500/30 bg-amber-500/10"
      )}
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1">
          {failed ? (
            <AlertTriangle className="size-4 shrink-0 text-destructive" />
          ) : restartRequired && !updateAvailable ? (
            <CheckCircle2 className="size-4 shrink-0 text-emerald-600 dark:text-emerald-400" />
          ) : (
            <Download className="size-4 shrink-0 text-amber-600 dark:text-amber-400" />
          )}

          <span className="font-medium">
            {failed
              ? "Eling update failed"
              : running
                ? "Installing Eling update"
                : updateAvailable
                  ? "Eling update available"
                  : "Eling update installed"}
          </span>

          <span className="text-muted-foreground">
            installed <code className="rounded bg-background/60 px-1">{installed}</code>
            {" · "}latest <code className="rounded bg-background/60 px-1">{latest}</code>
          </span>

          {status?.releaseUrl ? (
            <a
              href={status.releaseUrl}
              target="_blank"
              rel="noreferrer"
              className="text-xs underline underline-offset-3 hover:text-foreground"
            >
              Release notes
            </a>
          ) : null}

          {restartRequired ? (
            <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/15 px-2 py-0.5 text-[11px] font-medium text-emerald-700 dark:text-emerald-300">
              <RotateCcw className="size-3" />
              restart required
            </span>
          ) : null}
        </div>

        <div className="flex items-center gap-2">
          <Button
            size="sm"
            variant="outline"
            onClick={() => void checkNow()}
            disabled={checking || running}
            aria-label="Check for updates"
          >
            <RefreshCw className={cn("size-3.5", checking && "animate-spin")} />
            <span className="hidden sm:inline">Check</span>
          </Button>
          <Button
            size="sm"
            onClick={() => setConfirmOpen(true)}
            disabled={!updateAvailable || running || status?.installSupported === false}
            aria-label="Install the Eling update"
          >
            {running ? <Loader2 className="size-3.5 animate-spin" /> : <Download className="size-3.5" />}
            {running ? "Installing…" : "Install"}
          </Button>
        </div>
      </div>

      {running ? (
        <div className="flex items-center gap-2">
          <div
            className="h-1.5 flex-1 overflow-hidden rounded-full bg-muted"
            role="progressbar"
            aria-valuemin={0}
            aria-valuemax={100}
            aria-valuenow={percent}
            aria-label="Update progress"
          >
            <div
              className="h-full rounded-full bg-amber-500 transition-all"
              style={{ width: `${percent}%` }}
            />
          </div>
          <span className="shrink-0 text-xs text-muted-foreground">
            {phaseLabel} {percent}%
          </span>
        </div>
      ) : null}

      {!running && finished ? (
        <p
          className={cn(
            "text-xs",
            failed ? "text-destructive" : "text-muted-foreground"
          )}
        >
          {install?.result?.message}
          {install?.result?.nextStep ? ` ${install.result.nextStep}` : ""}
        </p>
      ) : null}

      {!running && !finished && restartRequired && status?.lastUpdate ? (
        <p className="text-xs text-muted-foreground">
          Updated from {status.lastUpdate.fromVersion} to {status.lastUpdate.installedVersion}
          {status.lastUpdate.status === "staged" ? " (staged, applied at the next startup)" : ""}.
          Restart the agent host (or reconnect the eling MCP server) to run the new binary.
        </p>
      ) : null}

      {status?.installSupported === false ? (
        <p className="text-xs text-muted-foreground">
          This Eling runs from a source checkout, so it has no installed release to
          replace. The released build updates itself from here.
        </p>
      ) : null}

      {error ? <p className="text-xs text-destructive">{error}</p> : null}

      <AlertDialog open={confirmOpen} onOpenChange={setConfirmOpen}>
        <AlertDialogContent className="w-[94vw] sm:max-w-lg">
          <AlertDialogHeader>
            <AlertDialogTitle>Install Eling {latest}?</AlertDialogTitle>
            <AlertDialogDescription>
              The backend binary and the dashboard UI on disk are replaced with the
              verified release. Running processes keep the old version until they
              restart, so the agent host has to restart afterwards to run the new one.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction onClick={() => void startInstall()}>
              Install update
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
