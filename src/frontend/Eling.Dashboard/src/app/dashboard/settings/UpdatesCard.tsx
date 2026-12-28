"use client"

import { useState } from "react"
import { Download, Loader2, RefreshCw, RotateCcw } from "lucide-react"

import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import { UpdateInstallDialog } from "@/components/update/update-install-dialog"
import { UpdateProgressBar } from "@/components/update/update-progress-bar"
import { describeUpdate, useUpdateStatus } from "@/components/update/use-update-status"
import { cn } from "@/lib/utils"

function titleFor(loaded: boolean, view: ReturnType<typeof describeUpdate>) {
  if (view.failed) return "Eling update failed"
  if (view.running) return "Installing Eling update"
  if (view.updateAvailable) return "Eling update available"
  if (view.restartRequired) return "Eling update installed"
  if (loaded) return "Eling is up to date"
  return "Eling updates"
}

/** Settings > Updates: installed and latest version, check, install with progress, and the outcome. */
export function UpdatesCard() {
  const { status, install, checking, error, checkNow, startInstall } = useUpdateStatus()
  const [confirmOpen, setConfirmOpen] = useState(false)

  const view = describeUpdate(status, install)
  const { running, failed, restartRequired } = view

  let resultText = ""
  if (!running && install?.result) {
    resultText = `${install.result.message} ${install.result.nextStep ?? ""}`.trim()
  } else if (!running && failed) {
    resultText = install?.message ?? ""
  } else if (!running && restartRequired && status?.lastUpdate) {
    const last = status.lastUpdate
    const staged = last.status === "staged" ? " (staged, applied at the next startup)" : ""
    resultText = `Updated from ${last.fromVersion} to ${last.installedVersion}${staged}. Restart the agent host (or reconnect the eling MCP server) to run the new binary.`
  }

  return (
    <Card>
      <CardHeader className="border-b">
        <CardTitle className="text-base">{titleFor(status !== null, view)}</CardTitle>
        <CardDescription>Installs verified Eling releases on this machine.</CardDescription>
      </CardHeader>

      <CardContent className="flex flex-col gap-4 pt-4">
        {error ? <p className="text-sm text-destructive">{error}</p> : null}

        {status ? (
          <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm text-muted-foreground">
            installed <code className="rounded bg-muted px-1 py-0.5 text-xs">{view.installed}</code>
            {" · "}latest <code className="rounded bg-muted px-1 py-0.5 text-xs">{view.latest}</code>
            {restartRequired ? (
              <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/15 px-2 py-0.5 text-[11px] font-medium text-emerald-700 dark:text-emerald-300">
                <RotateCcw className="size-3" />
                restart required
              </span>
            ) : null}
          </div>
        ) : (
          <p className="text-sm text-muted-foreground">Loading update status…</p>
        )}

        {status?.releaseUrl ? (
          <a
            href={status.releaseUrl}
            target="_blank"
            rel="noreferrer"
            className="w-fit text-xs underline underline-offset-3 hover:text-foreground"
          >
            Release notes
          </a>
        ) : null}

        {running ? (
          <div className="flex items-center gap-2">
            <UpdateProgressBar percent={view.percent} label="Update progress" />
            <span className="shrink-0 text-xs text-muted-foreground">
              {view.phaseLabel} {view.percent}%
            </span>
          </div>
        ) : null}

        {resultText ? (
          <p className={cn("text-sm", failed ? "text-destructive" : "text-muted-foreground")}>
            {resultText}
          </p>
        ) : null}

        {status?.installSupported === false ? (
          <p className="text-sm text-muted-foreground">
            This Eling runs from a source checkout, so it has no installed release to replace. The
            released build updates itself from here.
          </p>
        ) : null}

        <div className="flex flex-wrap items-center gap-2">
          <Button onClick={() => setConfirmOpen(true)} disabled={!view.canInstall}>
            {running ? <Loader2 className="animate-spin" /> : <Download />}
            {running ? "Installing…" : "Install"}
          </Button>
          <Button
            variant="outline"
            onClick={() => void checkNow()}
            disabled={checking || !view.canCheck}
          >
            <RefreshCw className={cn(checking && "animate-spin")} />
            Check for updates
          </Button>
        </div>
      </CardContent>

      <UpdateInstallDialog
        open={confirmOpen}
        onOpenChange={setConfirmOpen}
        latest={view.latest}
        onConfirm={() => {
          setConfirmOpen(false)
          void startInstall()
        }}
      />
    </Card>
  )
}
