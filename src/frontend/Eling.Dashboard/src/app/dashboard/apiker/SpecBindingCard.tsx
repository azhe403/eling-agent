"use client"

import { useState } from "react"
import { RefreshCw } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { Input } from "@/components/ui/input"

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
}

export function SpecBindingCard({ moduleName, spec, onChanged, onImport, onEdit }: Props) {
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

  const editAction = onEdit && (
    <CardAction>
      <Button size="sm" variant="outline" className="cursor-pointer" onClick={onEdit}>Edit module</Button>
    </CardAction>
  )

  if (!spec) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>{moduleName}</CardTitle>
          <CardDescription>
            Not bound to an OpenAPI document. Import one to be able to reimport it later.
          </CardDescription>
          {editAction}
        </CardHeader>
        <CardContent>
          <Button size="sm" className="cursor-pointer" onClick={onImport}>Import OpenAPI</Button>
        </CardContent>
      </Card>
    )
  }

  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_INTERVAL_MINUTES
  const error = failure ?? spec.lastError

  return (
    <Card>
      <CardHeader>
        <CardTitle>{moduleName}</CardTitle>
        <CardDescription className="break-all">
          Bound to {spec.kind === "url" ? spec.url : `file ${spec.originalFileName ?? "openapi.json"}`}
        </CardDescription>
        {editAction}
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        <p className="text-xs text-muted-foreground">
          {spec.operationCount} operations · last run {formatTime(spec.lastRunAt)}
        </p>
        {error && <p role="alert" className="text-sm text-destructive">Last import failed: {error}</p>}

        <div className="flex flex-wrap gap-2">
          {spec.kind === "url" ? (
            <Button
              size="sm"
              className="cursor-pointer"
              disabled={busy !== null}
              onClick={() => void perform("reimport", () => apikerApi.reimport(spec.id))}
            >
              <RefreshCw className={`size-4 ${busy === "reimport" ? "motion-safe:animate-spin" : ""}`} aria-hidden="true" />
              {busy === "reimport" ? "Reimporting" : "Reimport"}
            </Button>
          ) : (
            <Button size="sm" className="cursor-pointer" onClick={onImport}>Reimport from file</Button>
          )}
          <Button size="sm" variant="outline" className="cursor-pointer" onClick={onImport}>Change source</Button>
        </div>

        {spec.kind === "url" && (
          <div className="flex flex-wrap items-center gap-2 border-t pt-3 text-sm">
            <label className="flex cursor-pointer items-center gap-2">
              <input
                type="checkbox"
                className="size-4 cursor-pointer"
                checked={scheduled}
                onChange={(e) => setScheduled(e.target.checked)}
              />
              Auto reimport
            </label>
            <label className="flex items-center gap-2">
              every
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
            </label>
            <Button
              size="sm"
              variant="outline"
              className="cursor-pointer"
              disabled={busy !== null || (scheduled && !intervalValid)}
              onClick={() => void perform("schedule", () =>
                apikerApi.setSchedule(spec.id, scheduled, intervalValid ? minutes : MIN_INTERVAL_MINUTES))}
            >
              Save schedule
            </Button>
            <span className="w-full text-xs text-muted-foreground">
              {spec.scheduleEnabled
                ? `Next run ${formatTime(spec.nextRunAt)}. Host rules apply to automatic runs.`
                : `Off. Minimum interval is ${MIN_INTERVAL_MINUTES} minutes.`}
            </span>
          </div>
        )}
      </CardContent>
    </Card>
  )
}
