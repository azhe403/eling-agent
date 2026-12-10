"use client"

import { useEffect, useState } from "react"
import { RefreshCw } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Switch } from "@/components/ui/switch"

import { apikerApi, type ApikerSpecSource } from "./apiker-client"

const MIN_INTERVAL_MINUTES = 60

function formatTime(value: string | null) {
  return value ? new Date(value).toLocaleString() : "never"
}

type Props = {
  moduleId: string
  moduleName: string
  spec: ApikerSpecSource | null
  /** Reloads the workspace after the binding or its requests changed. */
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

/** The module's OpenAPI binding: import, reimport and the automatic schedule. */
export function ModuleSource({ moduleId, moduleName, spec, onChanged, onDirtyChange }: Props) {
  const [busy, setBusy] = useState<"import" | "reimport" | "schedule" | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [replacing, setReplacing] = useState(false)
  const [url, setUrl] = useState("")
  const [file, setFile] = useState<File | null>(null)
  // A file input cannot be cleared by value, so it is remounted instead.
  const [fileKey, setFileKey] = useState(0)
  const [scheduled, setScheduled] = useState(spec?.scheduleEnabled ?? false)
  const [interval, setIntervalValue] = useState(String(spec?.intervalMinutes ?? MIN_INTERVAL_MINUTES))

  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_INTERVAL_MINUTES
  const error = failure ?? spec?.lastError
  const scheduleChanged = spec !== null
    && (scheduled !== spec.scheduleEnabled || (scheduled && minutes !== spec.intervalMinutes))
  const dirty = scheduleChanged || url !== "" || file !== null

  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const perform = async (kind: "import" | "reimport" | "schedule", action: () => Promise<unknown>) => {
    setBusy(kind)
    setFailure(null)
    try {
      await action()
      return true
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Request failed")
      return false
    } finally {
      await onChanged()
      setBusy(null)
    }
  }

  const clearImport = () => {
    setUrl("")
    setFile(null)
    setFileKey((k) => k + 1)
  }

  const importSource = async () => {
    if (!url.trim() && !file) return setFailure("Enter an openapi.json URL or choose a file")
    // The endpoint requires a name that nothing displays, so one is derived.
    const done = await perform("import", () =>
      apikerApi.importOpenApi(moduleId, spec?.title ?? moduleName, url.trim(), file))
    if (done) {
      clearImport()
      setReplacing(false)
    }
  }

  const id = `apiker-source-${moduleId}`
  const showImport = spec === null || replacing

  return (
    <div className="flex max-w-2xl flex-col gap-4">
      {spec ? (
        <div className="flex flex-col gap-3">
          <div className="rounded-md bg-muted/50 px-3 py-2">
            <p className="text-sm wrap-anywhere">
              {spec.kind === "url" ? spec.url : `File ${spec.originalFileName ?? "openapi.json"}`}
            </p>
            <p className="text-xs text-muted-foreground">
              {spec.operationCount} {spec.operationCount === 1 ? "operation" : "operations"} · last run{" "}
              {formatTime(spec.lastRunAt)}
            </p>
          </div>
          {!showImport && (
            <>
              {error && <p role="alert" className="text-sm text-destructive">Last import failed: {error}</p>}
              <div className="flex flex-wrap gap-2">
                {spec.kind === "url" && (
                  <Button
                    className="cursor-pointer"
                    disabled={busy !== null}
                    onClick={() => void perform("reimport", () => apikerApi.reimport(spec.id))}
                  >
                    <RefreshCw className={busy === "reimport" ? "motion-safe:animate-spin" : ""} aria-hidden="true" />
                    {busy === "reimport" ? "Reimporting" : "Reimport"}
                  </Button>
                )}
                <Button variant="outline" className="cursor-pointer" onClick={() => setReplacing(true)}>
                  {spec.kind === "url" ? "Change source" : "Reimport from a new source"}
                </Button>
              </div>
            </>
          )}
        </div>
      ) : (
        <p className="text-sm text-muted-foreground">
          Not bound to a spec document. Import one to get its endpoints and to be able to reimport it later.
        </p>
      )}

      {showImport && (
        <form className="grid gap-2" onSubmit={(e) => { e.preventDefault(); void importSource() }}>
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          <Label htmlFor={`${id}-url`} className="text-xs font-normal text-muted-foreground">openapi.json URL</Label>
          <Input
            id={`${id}-url`}
            value={url}
            onChange={(e) => setUrl(e.target.value)}
            placeholder="https://.../openapi.json"
          />
          <Label htmlFor={`${id}-file`} className="text-xs font-normal text-muted-foreground">or a .json file</Label>
          <Input
            key={fileKey}
            id={`${id}-file`}
            type="file"
            accept=".json,application/json"
            onChange={(e) => setFile(e.target.files?.[0] ?? null)}
          />
          <p className="text-xs text-muted-foreground">
            OpenAPI 3.x, Swagger 2.0 or Postman Collection v2.x JSON is accepted.{spec && " This replaces the module's current source."}
          </p>
          <div className="flex justify-end gap-2">
            {spec && (
              <Button
                type="button"
                variant="outline"
                className="cursor-pointer"
                onClick={() => { clearImport(); setFailure(null); setReplacing(false) }}
              >
                Cancel
              </Button>
            )}
            <Button type="submit" className="cursor-pointer" disabled={busy !== null}>
              {busy === "import" ? "Importing" : "Import spec"}
            </Button>
          </div>
        </form>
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
    </div>
  )
}
