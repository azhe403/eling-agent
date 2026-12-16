"use client"

import { useEffect, useState } from "react"
import { ArrowDown, ArrowUp, Pencil, RefreshCw, Trash2, X } from "lucide-react"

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
import { effectiveSchedule, MIN_SCHEDULE_MINUTES } from "./source-schedule"
import { effectiveSourceName, generatedSourceName } from "./source-name"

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
  // The shared schedule is edited as one draft for the whole module.
  const [scheduleDraft, setScheduleDraft] = useState<{ enabled: boolean; interval: string } | null>(null)
  // The URL being corrected inline, tied to its source.
  const [urlEdit, setUrlEdit] = useState<{ id: string; value: string } | null>(null)
  // The custom name being edited inline, tied to its source.
  const [nameEdit, setNameEdit] = useState<{ id: string; value: string } | null>(null)

  const selected = specs.find((s) => s.id === selectedId) ?? specs[0] ?? null
  const sharedSchedule = effectiveSchedule(specs)
  const scheduled = scheduleDraft?.enabled ?? sharedSchedule.enabled
  const interval = scheduleDraft?.interval ?? String(sharedSchedule.intervalMinutes)
  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_SCHEDULE_MINUTES
  const scheduleChanged = scheduled !== sharedSchedule.enabled
    || (scheduled && minutes !== sharedSchedule.intervalMinutes)
  const urlDirty = urlEdit !== null && urlEdit.value.trim() !== (specs.find((s) => s.id === urlEdit.id)?.url ?? "")
  const nameDirty = nameEdit !== null && nameEdit.value.trim() !== (specs.find((s) => s.id === nameEdit.id)?.nameOverride ?? "")

  const dirty = url !== "" || file !== null || scheduleChanged || urlDirty || nameDirty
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
    await perform("resolve", () => apikerApi.resolveSources(moduleId))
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

  // Saves the inline URL edit; resolving right after applies it.
  const saveUrl = async (resolveAfter: boolean) => {
    if (urlEdit === null) return
    const target = urlEdit.id
    const value = urlEdit.value.trim()
    const done = await perform("edit", async () => {
      await apikerApi.updateSourceUrl(target, value)
      if (resolveAfter) await apikerApi.resolveSources(moduleId)
    })
    if (done) setUrlEdit(null)
  }

  // Saves the inline name edit; a blank value clears the override.
  const saveName = async () => {
    if (nameEdit === null) return
    const target = nameEdit.id
    const value = nameEdit.value.trim()
    const done = await perform("edit", () => apikerApi.updateSourceName(target, value === "" ? null : value))
    if (done) setNameEdit(null)
  }

  // One schedule for every URL source of the module.
  const saveSchedule = () => {
    void perform("schedule", async () => {
      await apikerApi.setModuleSchedule(moduleId, scheduled, intervalValid ? minutes : MIN_SCHEDULE_MINUTES)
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
              In use now: {effectiveSourceName(used)}.
            </p>
          )}
          <ol className="flex flex-col gap-1.5">
            {specs.map((spec, index) => {
              const editing = urlEdit?.id === spec.id ? urlEdit : null
              const naming = nameEdit?.id === spec.id ? nameEdit : null
              return (
              <li
                key={spec.id}
                className={`flex w-full flex-wrap items-center gap-2 rounded-md border px-2.5 py-2 ${selected?.id === spec.id ? "bg-muted/60" : ""}`}
              >
                <span className="w-4 text-xs text-muted-foreground tabular-nums">{index + 1}</span>
                {naming !== null ? (
                  <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
                    <Input
                      autoFocus
                      value={naming.value}
                      aria-label={`Name of ${effectiveSourceName(spec)}`}
                      placeholder={generatedSourceName(spec)}
                      className="h-7 min-w-0 flex-1 text-sm"
                      onChange={(e) => setNameEdit({ id: spec.id, value: e.target.value })}
                      onKeyDown={(e) => {
                        if (e.key === "Escape") setNameEdit(null)
                        if (e.key === "Enter") { e.preventDefault(); void saveName() }
                      }}
                    />
                    <Button
                      type="button"
                      size="sm"
                      className="h-7 cursor-pointer"
                      disabled={busy !== null}
                      onClick={() => void saveName()}
                    >
                      Save
                    </Button>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon-sm"
                      className="size-6 cursor-pointer text-muted-foreground"
                      title="Cancel"
                      aria-label="Cancel name edit"
                      onClick={() => setNameEdit(null)}
                    >
                      <X className="size-3" aria-hidden="true" />
                    </Button>
                  </div>
                ) : (
                  <>
                    <button
                      type="button"
                      className="flex min-w-0 flex-1 cursor-pointer items-baseline gap-2 text-left"
                      title={spec.kind === "url" ? spec.url ?? "" : `File ${spec.originalFileName ?? "openapi.json"}`}
                      onClick={() => setSelectedId(spec.id)}
                    >
                      <span className="truncate text-sm">{effectiveSourceName(spec)}</span>
                      <span className="shrink-0 text-xs text-muted-foreground">
                        {spec.kind === "url" ? "URL" : "file"} · {spec.operationCount} ops
                      </span>
                    </button>
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      className="size-6 cursor-pointer text-muted-foreground"
                      disabled={busy !== null}
                      title="Edit the name"
                      aria-label={`Edit the name of ${effectiveSourceName(spec)}`}
                      onClick={() => setNameEdit({ id: spec.id, value: spec.nameOverride ?? "" })}
                    >
                      <Pencil className="size-3" aria-hidden="true" />
                    </Button>
                  </>
                )}
                {statusBadge(spec)}
                <Button
                  variant="ghost"
                  size="icon-sm"
                  className="cursor-pointer"
                  disabled={busy !== null || index === 0}
                  title="Move up"
                  aria-label={`Move ${effectiveSourceName(spec)} up`}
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
                  aria-label={`Move ${effectiveSourceName(spec)} down`}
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
                  aria-label={`Delete ${effectiveSourceName(spec)}`}
                  onClick={() => setDeleting(spec)}
                >
                  <Trash2 aria-hidden="true" />
                </Button>
                {spec.kind === "url" && (
                  <div className="w-full pl-6">
                    {editing !== null ? (
                      <div className="flex flex-wrap items-center gap-1.5">
                        <Input
                          autoFocus
                          value={editing.value}
                          aria-invalid={!isHttpUrl(editing.value)}
                          aria-label={`URL of ${effectiveSourceName(spec)}`}
                          className="h-7 min-w-0 flex-1 font-mono text-xs"
                          onChange={(e) => setUrlEdit({ id: spec.id, value: e.target.value })}
                          onKeyDown={(e) => {
                            if (e.key === "Escape") setUrlEdit(null)
                            if (e.key === "Enter" && isHttpUrl(editing.value)) { e.preventDefault(); void saveUrl(false) }
                          }}
                        />
                        <Button
                          type="button"
                          variant="outline"
                          size="sm"
                          className="h-7 cursor-pointer"
                          disabled={busy !== null || !isHttpUrl(editing.value)}
                          onClick={() => void saveUrl(false)}
                        >
                          Save
                        </Button>
                        <Button
                          type="button"
                          size="sm"
                          className="h-7 cursor-pointer"
                          disabled={busy !== null || !isHttpUrl(editing.value)}
                          onClick={() => void saveUrl(true)}
                        >
                          Save &amp; resolve
                        </Button>
                        <Button
                          type="button"
                          variant="ghost"
                          size="icon-sm"
                          className="size-6 cursor-pointer text-muted-foreground"
                          title="Cancel"
                          aria-label="Cancel URL edit"
                          onClick={() => setUrlEdit(null)}
                        >
                          <X className="size-3" aria-hidden="true" />
                        </Button>
                      </div>
                    ) : (
                      <button
                        type="button"
                        className="flex w-full min-w-0 cursor-pointer items-center gap-1 text-left font-mono text-xs text-muted-foreground hover:text-foreground"
                        title="Edit the URL"
                        onClick={() => setUrlEdit({ id: spec.id, value: spec.url ?? "" })}
                      >
                        <span className="truncate">{spec.url}</span>
                        <Pencil className="size-3 shrink-0" aria-hidden="true" />
                      </button>
                    )}
                  </div>
                )}
              </li>
              )
            })}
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
              {selected.kind === "url" ? "URL source" : "File source"} · {effectiveSourceName(selected)} · last run {formatTime(selected.lastRunAt)}
            </p>
            <p className="font-mono text-xs wrap-anywhere">
              {selected.kind === "url" ? selected.url : selected.originalFileName ?? "openapi.json"}
            </p>
            {selected.lastError && (
              <p role="alert" className="text-xs text-destructive wrap-anywhere">{selected.lastError}</p>
            )}
          </div>
          {selected.kind !== "url" && (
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

      {specs.some((s) => s.kind === "url") && (
        <div className="flex flex-col gap-3 border-t pt-4">
          <p className="text-sm font-medium">Auto reimport - all sources</p>
          <p className="text-xs text-muted-foreground">
            One schedule for every URL source of this module. Last run{" "}
            {formatTime(specs.find((s) => s.lastRunAt)?.lastRunAt ?? null)}.
          </p>
          <Label className="cursor-pointer justify-between font-normal">
            Auto reimport
            <Switch
              className="cursor-pointer"
              checked={scheduled}
              onCheckedChange={(enabled) => setScheduleDraft({ enabled, interval })}
            />
          </Label>
          <div className="flex flex-wrap items-center gap-2">
            <Label className="font-normal">
              Every
              <Input
                type="number"
                min={MIN_SCHEDULE_MINUTES}
                className="w-24"
                value={interval}
                disabled={!scheduled}
                aria-invalid={scheduled && !intervalValid}
                onChange={(e) => setScheduleDraft({ enabled: scheduled, interval: e.target.value })}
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
            {sharedSchedule.enabled
              ? `Next run ${formatTime(specs.find((s) => s.nextRunAt)?.nextRunAt ?? null)}. Host rules apply to automatic runs.`
              : `Off. Minimum interval is ${MIN_SCHEDULE_MINUTES} minutes.`}
          </p>
        </div>
      )}

      <AlertDialog open={deleting !== null} onOpenChange={(open) => { if (!open) setDeleting(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete source {deleting ? effectiveSourceName(deleting) : ""}?</AlertDialogTitle>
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
