"use client"

import { useEffect, useState } from "react"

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
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Switch } from "@/components/ui/switch"

import { apikerApi, type ApikerSpecSource } from "./apiker-client"
import { DeleteSourceDialog } from "./DeleteSourceDialog"
import { movedIds } from "./source-order"
import { effectiveSchedule, MIN_SCHEDULE_MINUTES } from "./source-schedule"
import { useInlineDraft } from "./source-inline-edit"
import { SourceList } from "./SourceList"
import { SourceScheduleForm } from "./SourceScheduleForm"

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
 * that appends, and the shared schedule. The units below it own their own
 * markup; this component owns the state and the API calls they share.
 */
export function ModuleSource({ moduleId, moduleName, specs, onChanged, onDirtyChange }: Props) {
  const [busy, setBusy] = useState<"import" | "resolve" | "schedule" | "order" | "delete" | "edit" | "file" | null>(null)
  const [failure, setFailure] = useState<string | null>(null)
  const [url, setUrl] = useState("")
  const [file, setFile] = useState<File | null>(null)
  const [fileKey, setFileKey] = useState(0)
  const [deleting, setDeleting] = useState<ApikerSpecSource | null>(null)
  // Removal is off by default: it deletes requests and cannot be undone. It
  // applies to the reimports this panel starts, and goes back to off after one.
  const [removeMissing, setRemoveMissing] = useState(false)
  const [confirmingRemoveMissing, setConfirmingRemoveMissing] = useState(false)
  // What the last reimport did with removal, so a silent deletion count is visible.
  const [notice, setNotice] = useState<string | null>(null)
  // The shared schedule is edited as one draft for the whole module.
  const [scheduleDraft, setScheduleDraft] = useState<{ enabled: boolean; interval: string } | null>(null)
  // The URL and custom name being corrected inline, each tied to its source.
  const urlEdit = useInlineDraft()
  const nameEdit = useInlineDraft()
  const urlDraft = urlEdit.draft
  const nameDraft = nameEdit.draft

  const sharedSchedule = effectiveSchedule(specs)
  const scheduled = scheduleDraft?.enabled ?? sharedSchedule.enabled
  const interval = scheduleDraft?.interval ?? String(sharedSchedule.intervalMinutes)
  const minutes = Number(interval)
  const intervalValid = Number.isInteger(minutes) && minutes >= MIN_SCHEDULE_MINUTES
  const scheduleChanged = scheduled !== sharedSchedule.enabled
    || (scheduled && minutes !== sharedSchedule.intervalMinutes)
  const urlDirty = urlDraft !== null && urlDraft.value.trim() !== (specs.find((s) => s.id === urlDraft.id)?.url ?? "")
  const nameDirty = nameDraft !== null && nameDraft.value.trim() !== (specs.find((s) => s.id === nameDraft.id)?.nameOverride ?? "")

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

  const removedNotice = (count: number) =>
    count > 0
      ? `${count} request${count === 1 ? "" : "s"} no longer in the spec ${count === 1 ? "was" : "were"} removed.`
      : null

  const resolve = async () => {
    setNotice(null)
    const done = await perform("resolve", async () => {
      const result = await apikerApi.resolveSources(moduleId, removeMissing)
      setNotice(removedNotice(result.removed))
    })
    if (done) setRemoveMissing(false)
  }

  const move = async (spec: ApikerSpecSource, by: -1 | 1) => {
    const ids = movedIds(specs.map((s) => s.id), spec.id, by)
    if (ids === specs.map((s) => s.id)) return
    await perform("order", () => apikerApi.reorderSources(moduleId, ids))
  }

  const remove = async (spec: ApikerSpecSource) => {
    await perform("delete", () => apikerApi.deleteSource(spec.id))
  }

  // Replaces one source's document from an uploaded file: same source, order and name.
  const reimportFile = async (spec: ApikerSpecSource, file: File | null) => {
    if (!file) return
    setNotice(null)
    const done = await perform("file", async () => {
      const outcome = await apikerApi.reimportSourceFile(spec.id, file, removeMissing)
      setNotice(removedNotice(outcome.removed))
    })
    if (done) setRemoveMissing(false)
  }

  // Saves the inline URL edit; resolving right after applies it.
  const saveUrl = async (resolveAfter: boolean) => {
    if (urlDraft === null) return
    const target = urlDraft.id
    const value = urlDraft.value.trim()
    const done = await perform("edit", async () => {
      await apikerApi.updateSourceUrl(target, value)
      if (resolveAfter) await apikerApi.resolveSources(moduleId)
    })
    if (done) urlEdit.close()
  }

  // Saves the inline name edit; a blank value clears the override.
  const saveName = async () => {
    if (nameDraft === null) return
    const target = nameDraft.id
    const value = nameDraft.value.trim()
    const done = await perform("edit", () => apikerApi.updateSourceName(target, value === "" ? null : value))
    if (done) nameEdit.close()
  }

  // One schedule for every URL source of the module.
  const saveSchedule = () => {
    void perform("schedule", async () => {
      await apikerApi.setModuleSchedule(moduleId, scheduled, intervalValid ? minutes : MIN_SCHEDULE_MINUTES)
      setScheduleDraft(null)
    })
  }

  const id = `apiker-source-${moduleId}`

  return (
    <div className="flex w-full flex-col gap-4">
      <SourceList
        specs={specs}
        busy={busy !== null}
        resolving={busy === "resolve"}
        onResolve={resolve}
        urlDraft={urlDraft}
        nameDraft={nameDraft}
        onOpenUrl={(spec) => urlEdit.open(spec.id, spec.url ?? "")}
        onOpenName={(spec) => nameEdit.open(spec.id, spec.nameOverride ?? "")}
        onUrlChange={urlEdit.change}
        onNameChange={nameEdit.change}
        onCancelUrl={urlEdit.close}
        onCancelName={nameEdit.close}
        onSaveUrl={saveUrl}
        onSaveName={saveName}
        onMove={move}
        onReimportFile={(spec, file) => void reimportFile(spec, file)}
        onDelete={(spec) => setDeleting(spec)}
      />

      {specs.length > 0 && (
        <div className="flex flex-col gap-1 rounded-md border px-3 py-2">
          <Label className="cursor-pointer justify-between font-normal">
            Remove requests no longer in the spec
            <Switch
              className="cursor-pointer"
              checked={removeMissing}
              // Turning it on asks first; turning it off needs no confirmation.
              onCheckedChange={(on) => { if (on) setConfirmingRemoveMissing(true); else setRemoveMissing(false) }}
            />
          </Label>
          <p className="text-xs text-muted-foreground">
            Applies to the next reimport or resolve from this panel: requests tracked by this
            source that the document no longer declares are deleted. Manual and detached
            requests are not touched.
          </p>
        </div>
      )}
      {notice && <p role="status" className="text-xs text-muted-foreground">{notice}</p>}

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

      <SourceScheduleForm
        specs={specs}
        scheduled={scheduled}
        interval={interval}
        intervalValid={intervalValid}
        scheduleChanged={scheduleChanged}
        sharedEnabled={sharedSchedule.enabled}
        busy={busy !== null}
        onScheduledChange={(enabled) => setScheduleDraft({ enabled, interval })}
        onIntervalChange={(value) => setScheduleDraft({ enabled: scheduled, interval: value })}
        onSave={saveSchedule}
      />

      <DeleteSourceDialog
        source={deleting}
        onCancel={() => setDeleting(null)}
        onDelete={remove}
      />

      <AlertDialog
        open={confirmingRemoveMissing}
        onOpenChange={(open) => { if (!open) setConfirmingRemoveMissing(false) }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Remove requests no longer in the spec?</AlertDialogTitle>
            <AlertDialogDescription>
              On the next reimport or resolve, requests tracked by this source that the spec no
              longer declares are deleted. This cannot be undone. Manual and detached requests
              are not touched.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel
              className="cursor-pointer"
              onClick={() => { setRemoveMissing(false); setConfirmingRemoveMissing(false) }}
            >
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer"
              onClick={() => { setRemoveMissing(true); setConfirmingRemoveMissing(false) }}
            >
              Enable removal
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
