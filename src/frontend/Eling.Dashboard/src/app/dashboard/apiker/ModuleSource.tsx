"use client"

import { useEffect, useState } from "react"
import { ArrowDown, ArrowUp, RefreshCw, Trash2 } from "lucide-react"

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
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Switch } from "@/components/ui/switch"

import { apikerApi, type ApikerSpecSource } from "./apiker-client"
import { movedIds } from "./source-order"
import { isHttpUrl } from "./source-detail"

const MIN_INTERVAL_MINUTES = 60

function formatTime(value: string | null) {
  return value ? new Date(value).toLocaleString() : "never"
}

function statusBadge(spec: ApikerSpecSource) {
  switch (spec.lastStatus) {
    case "ok":
      return <Badge variant="secondary">in use</Badge>
    case "error":
      return <Badge variant="destructive">error</Badge>
    case "skipped":
      return <Badge variant="outline">skipped</Badge>
    default:
      return <Badge variant="outline">never run</Badge>
  }
}

type Props = {
  moduleId: string
  moduleName: string
  /** The module's sources, highest priority first. */
  specs: ApikerSpecSource[]
  /** Reloads the workspace after sources or requests changed. */
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

/**
 * The module's spec source chain: the list in priority order, an import form
 * that appends, reordering, removal, chain resolution and the schedule of the
 * selected source. A resolution tries the sources top-down and the first one
 * that fetches and parses wins.
 */
export function ModuleSource({ moduleId, moduleName, specs, onChanged, onDirtyChange }: Props) {
  const [busy, setBusy] = useState<"import" | "resolve" | "schedule" | "order" | "delete" | "edit" | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [url, setUrl] = useState("")
  const [file, setFile] = useState<File | null>(null)
  const [fileKey, setFileKey] = useState(0)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<ApikerSpecSource | null>(null)
  // Schedule edits live in a draft tied to one source; switching rows drops them.
  const [scheduleDraft, setScheduleDraft] = useState<{ id: string; enabled: boolean; interval: string } | null>(null)
  // The URL being corrected, tied to its source the same way.
  const [urlEdit, setUrlEdit] = useState<{ id: string; value: string } | null>(null)

  const selected = specs.find((s) => s.id === selectedId) ?? specs[0] ?? null
  const draft = scheduleDraft !== null && scheduleDraft.id === selected?.id ? scheduleDraft : null
  const scheduled = draft?.enabled ?? selected?.scheduleEnabled ?? false
  const interval = draft?.interval ?? String(selected?.intervalMinutes ?? MIN_INTERVAL_MINUTES)
  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_INTERVAL_MINUTES
  const scheduleChanged = selected !== null
    && (scheduled !== selected.scheduleEnabled || (scheduled && minutes !== selected.intervalMinutes))
  const urlDraft = urlEdit !== null && urlEdit.id === selected?.id ? urlEdit.value : (selected?.url ?? "")
  const urlDirty = selected?.kind === "url" && urlDraft.trim() !== (selected?.url ?? "")

  const dirty = url !== "" || file !== null || scheduleChanged || urlDirty
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const perform = async (kind: typeof busy, action: () => Promise<unknown>) => {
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
      apikerApi.importOpenApi(moduleId, specs[0]?.title ?? moduleName, url.trim(), file))
    if (done) clearImport()
  }

  const resolve = async () => {
    const done = await perform("resolve", () => apikerApi.resolveSources(moduleId))
    if (done) setScheduleDraft(null)
  }

  const move = async (spec: ApikerSpecSource, by: -1 | 1) => {
    const ids = movedIds(specs.map((s) => s.id), spec.id, by)
    if (ids === specs.map((s) => s.id)) return
    await perform("order", () => apikerApi.reorderSources(moduleId, ids))
  }

  const remove = async (spec: ApikerSpecSource) => {
    const done = await perform("delete", () => apikerApi.deleteSource(spec.id))
    if (done && selectedId === spec.id) setSelectedId(null)
  }

  // Corrects the selected source's URL; resolving right after applies it.
  const saveUrl = async (resolveAfter: boolean) => {
    if (!selected) return
    const target = selected.id
    const value = urlDraft.trim()
    const done = await perform("edit", async () => {
      await apikerApi.updateSourceUrl(target, value)
      if (resolveAfter) await apikerApi.resolveSources(moduleId)
    })
    if (done) {
      setUrlEdit(null)
      setScheduleDraft(null)
    }
  }

  const saveSchedule = () => {
    if (!selected) return
    void perform("schedule", async () => {
      await apikerApi.setSchedule(selected.id, scheduled, intervalValid ? minutes : MIN_INTERVAL_MINUTES)
      setScheduleDraft(null)
    })
  }

  const id = `apiker-source-${moduleId}`
  const used = specs.find((s) => s.lastStatus === "ok") ?? null

  return (
    <div className="flex w-full flex-col gap-4">
      {specs.length === 0 ? (
        <p className="text-sm text-muted-foreground">
          No spec source yet. Import one to get its endpoints; you can add more later and order them.
        </p>
      ) : (
        <div className="flex flex-col gap-2">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <p className="text-sm text-muted-foreground">
              Tried top-down: the first source that fetches and parses is used, the rest are skipped.
            </p>
            <Button
              className="cursor-pointer"
              disabled={busy !== null}
              onClick={() => void resolve()}
            >
              <RefreshCw className={busy === "resolve" ? "motion-safe:animate-spin" : ""} aria-hidden="true" />
              {busy === "resolve" ? "Resolving" : "Resolve chain"}
            </Button>
          </div>
          {used && (
            <p className="text-xs text-muted-foreground">
              In use now: {used.title ?? used.url ?? used.originalFileName ?? used.id}.
            </p>
          )}
          <ol className="flex flex-col gap-1.5">
            {specs.map((spec, index) => (
              <li
                key={spec.id}
                className={`flex w-full flex-wrap items-center gap-2 rounded-md border px-2.5 py-1.5 ${selected?.id === spec.id ? "bg-muted/60" : ""}`}
              >
                <span className="w-4 text-xs text-muted-foreground tabular-nums">{index + 1}</span>
                <button
                  type="button"
                  className="flex min-w-0 flex-1 cursor-pointer flex-col items-start gap-0.5 text-left"
                  title={spec.kind === "url" ? spec.url ?? "" : `File ${spec.originalFileName ?? "openapi.json"}`}
                  onClick={() => setSelectedId(spec.id)}
                >
                  <span className="flex w-full min-w-0 items-baseline gap-2">
                    <span className="truncate text-sm">
                      {spec.title ?? (spec.kind === "url" ? spec.url : spec.originalFileName) ?? spec.id}
                    </span>
                    <span className="shrink-0 text-xs text-muted-foreground">
                      {spec.kind === "url" ? "URL" : "file"} · {spec.operationCount} ops
                    </span>
                  </span>
                  {spec.kind === "url" && (
                    <span className="w-full truncate font-mono text-xs text-muted-foreground">{spec.url}</span>
                  )}
                </button>
                {statusBadge(spec)}
                <Button
                  variant="ghost"
                  size="icon-sm"
                  className="cursor-pointer"
                  disabled={busy !== null || index === 0}
                  title="Move up"
                  aria-label={`Move ${spec.id} up`}
                  onClick={() => void move(spec, -1)}
                >
                  <ArrowUp aria-hidden="true" />
                </Button>
                <Button
                  variant="ghost"
                  size="icon-sm"
                  className="cursor-pointer"
                  disabled={busy !== null || index === specs.length - 1}
                  title="Move down"
                  aria-label={`Move ${spec.id} down`}
                  onClick={() => void move(spec, 1)}
                >
                  <ArrowDown aria-hidden="true" />
                </Button>
                <Button
                  variant="ghost"
                  size="icon-sm"
                  className="cursor-pointer text-muted-foreground"
                  disabled={busy !== null}
                  title="Delete source"
                  aria-label={`Delete ${spec.id}`}
                  onClick={() => setDeleting(spec)}
                >
                  <Trash2 aria-hidden="true" />
                </Button>
              </li>
            ))}
          </ol>
          {specs.some((s) => s.lastError) && (
            <p role="alert" className="text-sm text-destructive">
              Last error: {specs.find((s) => s.lastError)?.lastError}
            </p>
          )}
        </div>
      )}

      {selected && (
        <div className="flex flex-col gap-3 rounded-md border p-3">
          <div className="flex flex-col gap-1">
            <div className="flex flex-wrap items-center gap-2">
              <p className="text-sm font-medium">Source detail</p>
              {statusBadge(selected)}
            </div>
            <p className="text-xs text-muted-foreground">
              {selected.kind === "url" ? "URL source" : "File source"} · last run {formatTime(selected.lastRunAt)}
            </p>
            <p className="font-mono text-xs wrap-anywhere">
              {selected.kind === "url" ? selected.url : selected.originalFileName ?? "openapi.json"}
            </p>
            {selected.lastError && (
              <p role="alert" className="text-xs text-destructive wrap-anywhere">{selected.lastError}</p>
            )}
          </div>
          {selected.kind === "url" ? (
            <div className="grid gap-2">
              <Label htmlFor={`${id}-edit-url`} className="text-xs font-normal text-muted-foreground">Source URL</Label>
              <Input
                id={`${id}-edit-url`}
                value={urlDraft}
                aria-invalid={!isHttpUrl(urlDraft)}
                onChange={(e) => setUrlEdit({ id: selected.id, value: e.target.value })}
              />
              {!isHttpUrl(urlDraft) && (
                <p className="text-xs text-destructive">Enter an absolute http or https URL.</p>
              )}
              <div className="flex flex-wrap justify-end gap-2">
                <Button
                  variant="outline"
                  className="cursor-pointer"
                  disabled={busy !== null || !urlDirty || !isHttpUrl(urlDraft)}
                  onClick={() => void saveUrl(false)}
                >
                  Save URL
                </Button>
                <Button
                  className="cursor-pointer"
                  disabled={busy !== null || !urlDirty || !isHttpUrl(urlDraft)}
                  onClick={() => void saveUrl(true)}
                >
                  Save &amp; resolve
                </Button>
              </div>
            </div>
          ) : (
            <p className="text-xs text-muted-foreground">A file source has no URL; reimport the file to change it.</p>
          )}
        </div>
      )}

      <form className="grid gap-2" onSubmit={(e) => { e.preventDefault(); void importSource() }}>
        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        <Label htmlFor={`${id}-url`} className="text-xs font-normal text-muted-foreground">Add a source - openapi.json URL</Label>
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
          OpenAPI 3.x, Swagger 2.0 or Postman Collection v2.x JSON is accepted. A new source is added after the existing ones; reorder it above if it should be tried first.
        </p>
        <div className="flex justify-end">
          <Button type="submit" className="cursor-pointer" disabled={busy !== null}>
            {busy === "import" ? "Importing" : "Import spec"}
          </Button>
        </div>
      </form>

      {selected?.kind === "url" && (
        <div className="flex flex-col gap-3 border-t pt-4">
          <p className="text-xs text-muted-foreground">
            Schedule of {selected.title ?? selected.url ?? selected.id}. Last run {formatTime(selected.lastRunAt)}.
          </p>
          <Label className="cursor-pointer justify-between font-normal">
            Auto reimport
            <Switch
              className="cursor-pointer"
              checked={scheduled}
              onCheckedChange={(enabled) => setScheduleDraft({ id: selected.id, enabled, interval })}
            />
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
                onChange={(e) => setScheduleDraft({ id: selected.id, enabled: scheduled, interval: e.target.value })}
              />
              minutes
            </Label>
            <Button
              variant="outline"
              className="ml-auto cursor-pointer"
              disabled={busy !== null || !scheduleChanged || (scheduled && !intervalValid)}
              onClick={saveSchedule}
            >
              Save schedule
            </Button>
          </div>
          <p className="text-xs text-muted-foreground">
            {selected.scheduleEnabled
              ? `Next run ${formatTime(selected.nextRunAt)}. Host rules apply to automatic runs.`
              : `Off. Minimum interval is ${MIN_INTERVAL_MINUTES} minutes.`}
          </p>
        </div>
      )}

      <AlertDialog open={deleting !== null} onOpenChange={(open) => { if (!open) setDeleting(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete source {deleting?.title ?? deleting?.url ?? deleting?.originalFileName ?? deleting?.id}?</AlertDialogTitle>
            <AlertDialogDescription>
              Its payload file is removed from the chain. The requests it generated stay until the next resolve.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer">Cancel</AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer"
              onClick={() => {
                const target = deleting
                setDeleting(null)
                if (target) void remove(target)
              }}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
