"use client"

import { useState } from "react"
import { AlertTriangle, CheckCircle2, Download, Loader2, RefreshCw, RotateCcw } from "lucide-react"

import { Button } from "@/components/ui/button"
import { cn } from "@/lib/utils"
import { UpdateInstallDialog } from "./update-install-dialog"
import { UpdateProgressBar } from "./update-progress-bar"
import { describeUpdate, useUpdateStatus } from "./use-update-status"

export type {
  UpdateInstallResult,
  UpdateInstallState,
  UpdateLastRecord,
  UpdateStatusView,
} from "./use-update-status"

/**
 * Dashboard-wide update strip: versions, Install with confirmation, live progress
 * and the outcome. It renders nothing when there is nothing to say.
 */
export function UpdateBanner({ pollIntervalMs = 1000 }: { pollIntervalMs?: number }) {
  const { status, install, checking, error, checkNow, startInstall } = useUpdateStatus({
    pollIntervalMs,
  })
  const [confirmOpen, setConfirmOpen] = useState(false)

  const view = describeUpdate(status, install)
  const failed = view.failed
  const visible = view.updateAvailable || view.restartRequired || view.running || failed

  if (!visible) {
    return null
  }

  const { running, finished, updateAvailable, restartRequired, percent, phaseLabel } = view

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
            installed <code className="rounded bg-background/60 px-1">{view.installed}</code>
            {" · "}latest <code className="rounded bg-background/60 px-1">{view.latest}</code>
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
            disabled={!view.canInstall}
            aria-label="Install the Eling update"
          >
            {running ? <Loader2 className="size-3.5 animate-spin" /> : <Download className="size-3.5" />}
            {running ? "Installing…" : "Install"}
          </Button>
        </div>
      </div>

      {running ? (
        <div className="flex items-center gap-2">
          <UpdateProgressBar percent={percent} label="Update progress" />
          <span className="shrink-0 text-xs text-muted-foreground">
            {phaseLabel} {percent}%
          </span>
        </div>
      ) : null}

      {!running && finished ? (
        <p className={cn("text-xs", failed ? "text-destructive" : "text-muted-foreground")}>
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
          This Eling runs from a source checkout, so it has no installed release to replace. The
          released build updates itself from here.
        </p>
      ) : null}

      {error ? <p className="text-xs text-destructive">{error}</p> : null}

      <UpdateInstallDialog
        open={confirmOpen}
        onOpenChange={setConfirmOpen}
        latest={view.latest}
        onConfirm={() => {
          setConfirmOpen(false)
          void startInstall()
        }}
      />
    </div>
  )
}
