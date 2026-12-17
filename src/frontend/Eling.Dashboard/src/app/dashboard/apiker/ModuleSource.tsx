"use client"

import { useEffect, useState } from "react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

import { apikerApi, type ApikerSpecSource } from "./apiker-client"
import { DeleteSourceDialog } from "./DeleteSourceDialog"
import { movedIds } from "./source-order"
import { effectiveSchedule, MIN_SCHEDULE_MINUTES } from "./source-schedule"
import { SourceDetail } from "./SourceDetail"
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
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<ApikerSpecSource | null>(null)
  // The shared schedule is edited as one draft for the whole module.
  const [scheduleDraft, setScheduleDraft] = useState<{ enabled: boolean; interval: string } | null>(null)
  // The URL and custom name being corrected inline, each tied to its source.
  const urlEdit = useInlineDraft()
  const nameEdit = useInlineDraft()
  const urlDraft = urlEdit.draft
  const nameDraft = nameEdit.draft

  const selected = specs.find((s) => s.id === selectedId) ?? specs[0] ?? null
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

  // Replaces one source's document from an uploaded file: same source, order and name.
  const reimportFile = async (spec: ApikerSpecSource, file: File | null) => {
    if (!file) return
    await perform("file", () => apikerApi.reimportSourceFile(spec.id, file))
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
        selectedId={selectedId}
        onSelect={setSelectedId}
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
        onDelete={(spec) => setDeleting(spec)}
      />

      {selected && (
        <SourceDetail
          source={selected}
          onReimportFile={(file) => void reimportFile(selected, file)}
          onDelete={() => setDeleting(selected)}
        />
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
    </div>
  )
}
