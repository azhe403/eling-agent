"use client"

import { useState } from "react"
import { RefreshCw } from "lucide-react"

import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Switch } from "@/components/ui/switch"

import { apikerApi, type ApikerSpecSource } from "./apiker-client"

const MIN_INTERVAL_MINUTES = 60

function formatTime(value: string | null) {
  return value ? new Date(value).toLocaleString() : "never"
}

type Props = {
  moduleName: string
  spec: ApikerSpecSource | null
  /** Reloads the workspace after the binding or its requests changed. */
  onChanged: () => Promise<void>
  /** Opens the import dialog, used to bind or to pick a new file. */
  onImport: () => void
  /** Absent until the module's details have loaded. */
  onEdit?: () => void
  onClose: () => void
}

/** Mounted only while open, so the schedule fields start from the stored values. */
export function ModuleDialog({ moduleName, spec, onChanged, onImport, onEdit, onClose }: Props) {
  const [busy, setBusy] = useState<"reimport" | "schedule" | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [scheduled, setScheduled] = useState(spec?.scheduleEnabled ?? false)
  const [interval, setIntervalValue] = useState(String(spec?.intervalMinutes ?? MIN_INTERVAL_MINUTES))

  const perform = async (kind: "reimport" | "schedule", action: () => Promise<unknown>) => {
    setBusy(kind)
    setFailure(null)
    try {
      await action()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Request failed")
    } finally {
      await onChanged()
      setBusy(null)
    }
  }

  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_INTERVAL_MINUTES
  const error = failure ?? spec?.lastError
  const scheduleChanged = spec !== null
    && (scheduled !== spec.scheduleEnabled || (scheduled && minutes !== spec.intervalMinutes))

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent className="max-h-[85svh] overflow-y-auto sm:max-w-xl">
        <DialogHeader className="pr-8">
          <DialogTitle>{moduleName}</DialogTitle>
          <DialogDescription>
            {spec
              ? "OpenAPI source of this module."
              : "Not bound to an OpenAPI document. Import one to be able to reimport it later."}
          </DialogDescription>
        </DialogHeader>

        {spec && (
          <div className="flex flex-col gap-3">
            <div className="rounded-md bg-muted/50 px-3 py-2">
              <p className="text-sm wrap-anywhere">
                {spec.kind === "url" ? spec.url : `File ${spec.originalFileName ?? "openapi.json"}`}
              </p>
              <p className="text-xs text-muted-foreground">
                {spec.operationCount} {spec.operationCount === 1 ? "operation" : "operations"} · last run {formatTime(spec.lastRunAt)}
              </p>
            </div>
            {error && <p role="alert" className="text-sm text-destructive">Last import failed: {error}</p>}

            <div className="flex flex-wrap gap-2">
              {spec.kind === "url" ? (
                <Button
                  className="cursor-pointer"
                  disabled={busy !== null}
                  onClick={() => void perform("reimport", () => apikerApi.reimport(spec.id))}
                >
                  <RefreshCw className={busy === "reimport" ? "motion-safe:animate-spin" : ""} aria-hidden="true" />
                  {busy === "reimport" ? "Reimporting" : "Reimport"}
                </Button>
              ) : (
                <Button className="cursor-pointer" onClick={onImport}>Reimport from file</Button>
              )}
              <Button variant="outline" className="cursor-pointer" onClick={onImport}>Change source</Button>
            </div>
          </div>
        )}

        {spec?.kind === "url" && (
          <div className="flex flex-col gap-3 border-t pt-4">
            <Label className="cursor-pointer justify-between font-normal">
              Auto reimport
              <Switch className="cursor-pointer" checked={scheduled} onCheckedChange={setScheduled} />
            </Label>
            <div className="flex flex-wrap items-center gap-2">
              <Label className="font-normal">
                Every
                <Input
                  type="number"
                  min={MIN_INTERVAL_MINUTES}
                  className="w-24"
                  value={interval}
                  disabled={!scheduled}
                  aria-invalid={scheduled && !intervalValid}
                  onChange={(e) => setIntervalValue(e.target.value)}
                />
                minutes
              </Label>
              <Button
                variant="outline"
                className="ml-auto cursor-pointer"
                disabled={busy !== null || !scheduleChanged || (scheduled && !intervalValid)}
                onClick={() => void perform("schedule", () =>
                  apikerApi.setSchedule(spec.id, scheduled, intervalValid ? minutes : MIN_INTERVAL_MINUTES))}
              >
                Save schedule
              </Button>
            </div>
            <p className="text-xs text-muted-foreground">
              {spec.scheduleEnabled
                ? `Next run ${formatTime(spec.nextRunAt)}. Host rules apply to automatic runs.`
                : `Off. Minimum interval is ${MIN_INTERVAL_MINUTES} minutes.`}
            </p>
          </div>
        )}

        <DialogFooter className="border-t pt-4 sm:justify-between">
          {onEdit
            ? <Button variant="ghost" className="cursor-pointer sm:-ml-2.5" onClick={onEdit}>Edit module</Button>
            : <span />}
          {spec === null && <Button className="cursor-pointer" onClick={onImport}>Import OpenAPI</Button>}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
