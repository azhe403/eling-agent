"use client"

import { useEffect, useState } from "react"
import { Ellipsis, Filter, Plus, Trash2, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

import { apikerApi, type ApikerHeaderResolution, type ApikerModule } from "./apiker-client"
import { CodeEditor } from "./CodeEditor"
import { EnvironmentCombobox } from "./EnvironmentCombobox"
import { conditionLabel, draftIsDirty, draftToHeaders, headerValueHasLineBreak, headersToDraft, MATCH_MODES, modeLabel, type ConditionEntry, type HeaderDraft, type InheritedGroup, type MatchMode } from "./header-text"

type Props = {
  module: ApikerModule
  /** What the ancestors already send, outermost first. */
  inherited: InheritedGroup[]
  /** The active environment, whose conditions decide what is sent. */
  environmentName: string | null
  /** Every environment name known here and on the ancestors, for suggestions. */
  environmentNames: string[]
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

type EditableHeader = HeaderDraft & { key: string }
type ValueEdit = { key: string; value: string; failure: string | null }
type ConditionEdit = {
  key: string
  entries: { only: ConditionEntry[]; except: ConditionEntry[] }
  drafts: {
    only: { name: string; mode: MatchMode }
    except: { name: string; mode: MatchMode }
  }
}
/** One existing condition chip being edited inline: its list, position and draft. */
type EntryEdit = {
  kind: "only" | "except"
  index: number
  name: string
  mode: MatchMode
}

/** The header row's condition button: a funnel with a count, or "always" when it has none. */
function ConditionButton({ row, onOpen }: { row: EditableHeader; onOpen: () => void }) {
  const summary = conditionLabel({ onlyInEnvironments: row.onlyIn, exceptInEnvironments: row.exceptIn })
  const count = (row.onlyIn?.length ?? 0) + (row.exceptIn?.length ?? 0)
  return (
    <Button
      type="button"
      variant="ghost"
      size="sm"
      className={`cursor-pointer gap-1 px-1.5 font-mono text-xs ${
        count > 0 ? "text-foreground" : "text-muted-foreground"}`}
      title={summary === null ? "Environment condition: always" : `Environment condition: ${summary}`}
      aria-label={`Condition for header ${row.name || "unnamed"}: ${summary ?? "always"}`}
      onClick={onOpen}
    >
      <Filter className="size-3" aria-hidden="true" />
      {count > 0
        ? <span className="rounded-full bg-muted px-1.5 text-[10px] tabular-nums">{count}</span>
        : "always"}
    </Button>
  )
}

/** Remounted after each save, so the rows start from the stored headers. */
export function ModuleHeaders({ module, inherited, environmentName, environmentNames, onChanged, onDirtyChange }: Props) {
  const [rows, setRows] = useState<EditableHeader[]>(() =>
    headersToDraft(module.headers).map((header, index) => ({ ...header, key: `header-${index}` })))
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)
  const [edit, setEdit] = useState<ValueEdit | null>(null)
  const [condition, setCondition] = useState<ConditionEdit | null>(null)
  // A short line under the condition lists, e.g. a refused duplicate.
  const [conditionNote, setConditionNote] = useState<string | null>(null)
  // The existing chip being renamed or re-moded inline, if any.
  const [entryEdit, setEntryEdit] = useState<EntryEdit | null>(null)
  // What the backend says a request of this module sends or skips right now.
  const [resolution, setResolution] = useState<ApikerHeaderResolution | null>(null)

  useEffect(() => {
    let cancelled = false
    apikerApi.headerResolution(module.id, environmentName)
      .then((next) => { if (!cancelled) setResolution(next) })
      .catch((e: unknown) => { console.warn("Could not load the header resolution", e) })
    return () => { cancelled = true }
  }, [module.id, module.updatedAt, environmentName])

  const dirty = draftIsDirty(module.headers, rows)
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const newKey = () => `header-${crypto.randomUUID()}`

  const change = (key: string, patch: Partial<HeaderDraft>) => {
    setFailure(null)
    setRows((prev) => prev.map((row) => (row.key === key ? { ...row, ...patch } : row)))
  }

  // Appends the typed environment to one condition list of the open dialog.
  const addConditionEntry = (kind: "only" | "except") => {
    if (!condition) return
    const name = condition.drafts[kind].name.trim()
    const mode = condition.drafts[kind].mode
    if (!name) return
    if (condition.entries[kind].some((entry) =>
      entry.name.toLowerCase() === name.toLowerCase() && entry.mode === mode)) {
      setConditionNote(`${name} (${modeLabel(mode)}) is already in the list.`)
      return
    }
    setConditionNote(null)
    setCondition({
      ...condition,
      entries: { ...condition.entries, [kind]: [...condition.entries[kind], { name, mode }] },
      drafts: { ...condition.drafts, [kind]: { name: "", mode } },
    })
  }

  const patchEntry = (kind: "only" | "except", index: number, patch: Partial<ConditionEntry>) =>
    setCondition((current) => current && ({
      ...current,
      entries: {
        ...current.entries,
        [kind]: current.entries[kind].map((entry, at) => (at === index ? { ...entry, ...patch } : entry)),
      },
    }))

  // Saves the inline chip edit: a blank name or a duplicate stays in the editor
  // with a note instead of being written back.
  const saveEntryEdit = () => {
    if (!entryEdit || !condition) return
    const name = entryEdit.name.trim()
    if (!name) {
      setConditionNote("An environment name is required.")
      return
    }
    if (condition.entries[entryEdit.kind].some((entry, at) =>
      at !== entryEdit.index && entry.name.toLowerCase() === name.toLowerCase() && entry.mode === entryEdit.mode)) {
      setConditionNote(`${name} (${modeLabel(entryEdit.mode)}) is already in the list.`)
      return
    }
    patchEntry(entryEdit.kind, entryEdit.index, { name, mode: entryEdit.mode })
    setEntryEdit(null)
    setConditionNote(null)
  }

  const applyEdit = () => {
    if (edit === null) return
    if (headerValueHasLineBreak(edit.value)) {
      setEdit({ ...edit, failure: "A header value cannot contain a line break" })
      return
    }
    change(edit.key, { value: edit.value })
    setEdit(null)
  }

  const save = async () => {
    const headers = draftToHeaders(rows)
    if (typeof headers === "string") return setFailure(headers)
    setSaving(true)
    setFailure(null)
    try {
      await apikerApi.updateModule(module.id, module.name, module.parentId, module.description, headers)
      await onChanged()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Failed to save the headers")
    } finally {
      setSaving(false)
    }
  }

  // Discards local edits and returns the rows to the stored headers.
  const cancel = () => {
    setRows(headersToDraft(module.headers).map((header, index) => ({ ...header, key: `header-${index}` })))
    setFailure(null)
  }

  return (
    <div className="flex max-w-2xl flex-col gap-5">
      <p className="text-sm text-muted-foreground">
        Sent with every request of this module and of the modules inside it. A header set closer to the request
        replaces one with the same name: the environment replaces these, and the request replaces both.
      </p>

      {inherited.length > 0 && (
        <div className="flex flex-col gap-3">
          <p className="text-sm font-medium">Inherited</p>
          {inherited.map((group) => (
            <div key={group.ownerName} className="rounded-md bg-muted/50 px-3 py-2">
              <p className="mb-1 text-xs text-muted-foreground">From {group.ownerName}</p>
              <ul className="flex flex-col gap-0.5 font-mono text-xs">
                {group.headers.map((header) => (
                  <li key={header.name}>
                    <span className={`wrap-anywhere ${header.replaced || header.enabled === false ? "text-muted-foreground line-through" : ""}`}>
                      {header.name}: {header.value}
                    </span>
                    {header.replaced && <span className="ml-2 text-muted-foreground">replaced here</span>}
                    {header.enabled === false && <span className="ml-2 text-muted-foreground">disabled</span>}
                    {conditionLabel(header) && <span className="ml-2 text-muted-foreground">({conditionLabel(header)})</span>}
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      )}

      {resolution && resolution.skipped.length > 0 && (
        <div className="flex flex-col gap-1 rounded-md border border-dashed px-3 py-2">
          <p className="text-sm font-medium">
            Skipped for {resolution.environment ?? "no active environment"}
          </p>
          <ul className="flex flex-col gap-0.5 font-mono text-xs text-muted-foreground">
            {resolution.skipped.map((entry) => (
              <li key={`${entry.owner}:${entry.header.name}`} className="wrap-anywhere">
                {entry.header.name}
                <span className="ml-1 font-sans">from {entry.owner} · {entry.reason}</span>
              </li>
            ))}
          </ul>
        </div>
      )}

      <form className="flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); void save() }}>
        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        <p className="text-sm font-medium">This module</p>

        {rows.length > 0 && (
          <div className="grid grid-cols-[auto_minmax(0,1fr)_minmax(0,1.5fr)_auto_auto] gap-2">
            <span />
            <Label className="text-xs font-normal text-muted-foreground">Name</Label>
            <Label className="text-xs font-normal text-muted-foreground">Value</Label>
            <Label className="text-xs font-normal text-muted-foreground">Condition</Label>
            <span />
            {rows.map((row) => (
              <div key={row.key} className="col-span-5 grid grid-cols-subgrid items-center gap-2">
                <Checkbox
                  className="cursor-pointer"
                  checked={row.enabled}
                  aria-label={row.name ? `Enable header ${row.name}` : "Enable header"}
                  onCheckedChange={(enabled) => change(row.key, { enabled })}
                />
                <Input
                  aria-label="Header name"
                  value={row.name}
                  placeholder="X-Request-Id"
                  spellCheck={false}
                  className={row.enabled ? undefined : "opacity-60"}
                  onChange={(e) => change(row.key, { name: e.target.value })}
                />
                <div className="flex min-w-0 items-center gap-1">
                  <Input
                    aria-label="Header value"
                    value={row.value}
                    placeholder="value"
                    spellCheck={false}
                    className={`min-w-0 flex-1 ${row.enabled ? "" : "opacity-60"}`}
                    onChange={(e) => change(row.key, { value: e.target.value })}
                  />
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-sm"
                    className="cursor-pointer shrink-0 text-muted-foreground"
                    title="Edit long value"
                    aria-label="Edit long value"
                    onClick={() => setEdit({ key: row.key, value: row.value, failure: null })}
                  >
                    <Ellipsis className="size-4" aria-hidden="true" />
                  </Button>
                </div>
                  <ConditionButton
                    row={row}
                    onOpen={() => {
                      setConditionNote(null)
                      setCondition({
                        key: row.key,
                        entries: { only: row.onlyIn ?? [], except: row.exceptIn ?? [] },
                        drafts: { only: { name: "", mode: "exact" }, except: { name: "", mode: "exact" } },
                      })
                    }}
                  />
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  className="cursor-pointer text-muted-foreground hover:text-destructive"
                  title="Remove header"
                  aria-label="Remove header"
                  onClick={() => { setFailure(null); setRows((prev) => prev.filter((r) => r.key !== row.key)) }}
                >
                  <Trash2 className="size-4" aria-hidden="true" />
                </Button>
              </div>
            ))}
          </div>
        )}

        <Button
          type="button"
          variant="outline"
          className="cursor-pointer justify-start gap-1.5"
          onClick={() => {
            setFailure(null)
            setRows((prev) => [...prev, { key: newKey(), name: "", value: "", enabled: true }])
          }}
        >
          <Plus aria-hidden="true" /> Add header
        </Button>

        <p className="text-xs text-muted-foreground">
          Values are stored as plain text, so keep long-lived secrets out of them.
        </p>
        <div className="mt-1 flex justify-end gap-2">
          <Button
            type="button"
            variant="outline"
            className="cursor-pointer"
            disabled={saving || !dirty}
            onClick={cancel}
          >
            Cancel
          </Button>
          <Button type="submit" className="cursor-pointer" disabled={saving || !dirty}>
            {saving ? "Saving" : "Save"}
          </Button>
        </div>
      </form>

      {edit !== null && (
        <Dialog open onOpenChange={(open) => { if (!open) setEdit(null) }}>
          <DialogContent className="flex h-[38rem] max-h-[85svh] max-w-2xl flex-col gap-0 p-0 sm:max-w-2xl">
            <DialogHeader className="shrink-0 border-b px-6 py-4">
              <DialogTitle>Header value</DialogTitle>
              <DialogDescription>
                Edit the full value here. A header value must stay on one line.
              </DialogDescription>
            </DialogHeader>
            <div className="flex min-h-0 flex-1 flex-col gap-2 px-6 py-4">
              <div className="min-h-0 flex-1">
                <CodeEditor
                  label="Header value"
                  language="plaintext"
                  height="100%"
                  value={edit.value}
                  onChange={(value) => setEdit((current) => current && { ...current, value, failure: null })}
                  onSubmit={applyEdit}
                />
              </div>
              {edit.failure && <p role="alert" className="text-sm text-destructive">{edit.failure}</p>}
              <p className="shrink-0 text-xs text-muted-foreground">Ctrl+Enter applies the value.</p>
            </div>
            <DialogFooter className="shrink-0 border-t px-6 py-4">
              <Button type="button" variant="outline" className="cursor-pointer" onClick={() => setEdit(null)}>
                Cancel
              </Button>
              <Button type="button" className="cursor-pointer" onClick={applyEdit}>
                Apply
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
      )}

      {condition !== null && (
        <Dialog open onOpenChange={(open) => { if (!open) { setCondition(null); setEntryEdit(null) } }}>
          <DialogContent className="sm:max-w-md">
            <DialogHeader>
              <DialogTitle>Header condition</DialogTitle>
              <DialogDescription>
                Choose when this header is sent, by environment name. With nothing listed it is always sent. If an environment matches both lists, it is not sent.
              </DialogDescription>
            </DialogHeader>
            <div className="grid gap-4">
              {(["only", "except"] as const).map((kind) => (
                <div key={kind} className="grid gap-1.5">
                  <Label htmlFor={`apiker-condition-${kind}`} className="text-xs font-normal text-muted-foreground">
                    {kind === "only" ? "Send only when environment is" : "Never send when environment is"}
                  </Label>
                  {condition.entries[kind].length > 0 && (
                    <div
                      role="list"
                      aria-label={`${kind === "only" ? "Send only when environment is" : "Never send when environment is"} conditions`}
                      className="flex flex-col gap-1"
                    >
                      {condition.entries[kind].map((entry, index) => {
                        const editing = entryEdit?.kind === kind && entryEdit.index === index ? entryEdit : null
                        return editing !== null ? (
                          <div
                            key={`edit:${index}`}
                            role="listitem"
                            className="flex flex-wrap items-center gap-1.5 rounded-md border px-1.5 py-1"
                            onKeyDownCapture={(e) => {
                              // Escape cancels this edit, not the whole condition dialog.
                              if (e.key !== "Escape") return
                              e.preventDefault()
                              e.stopPropagation()
                              setEntryEdit(null)
                            }}
                          >
                            <EnvironmentCombobox
                              id={`apiker-condition-edit-${kind}-${index}`}
                              ariaLabel="Condition name"
                              autoFocus
                              value={editing.name}
                              options={environmentNames}
                              onChange={(name) => setEntryEdit({ ...editing, name })}
                              onEnter={saveEntryEdit}
                              onEscape={() => setEntryEdit(null)}
                            />
                            <Select
                              value={editing.mode}
                              onValueChange={(mode) => setEntryEdit({ ...editing, mode: mode as MatchMode })}
                            >
                              <SelectTrigger className="h-7 w-32 cursor-pointer" aria-label="Match mode">
                                <SelectValue>
                                  {() => MATCH_MODES.find((option) => option.value === editing.mode)?.label ?? "Exact match"}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                {MATCH_MODES.map((option) => (
                                  <SelectItem key={option.value} value={option.value} className="cursor-pointer">
                                    {option.label}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                            <Button type="button" size="sm" className="cursor-pointer" onClick={saveEntryEdit}>
                              Save
                            </Button>
                            <Button
                              type="button"
                              size="sm"
                              variant="ghost"
                              className="cursor-pointer"
                              onClick={() => setEntryEdit(null)}
                            >
                              Cancel
                            </Button>
                          </div>
                        ) : (
                          <span
                            key={`${entry.name}:${entry.mode}:${index}`}
                            role="listitem"
                            className="flex items-center gap-1 rounded-md border px-1.5 py-0.5 text-xs"
                          >
                            <button
                              type="button"
                              className="flex min-w-0 flex-1 cursor-pointer items-center gap-1 text-left hover:text-foreground"
                              title="Edit this condition"
                              aria-label={`Edit condition ${entry.name}`}
                              onClick={() => {
                                setConditionNote(null)
                                setEntryEdit({ kind, index, name: entry.name, mode: entry.mode })
                              }}
                            >
                              <span className="truncate font-mono">{entry.name}</span>
                              <span className="text-muted-foreground">({modeLabel(entry.mode)})</span>
                            </button>
                            <button
                              type="button"
                              className="cursor-pointer text-muted-foreground hover:text-destructive"
                              aria-label={`Remove ${entry.name}`}
                              onClick={() => {
                                setCondition((current) => current && ({
                                  ...current,
                                  entries: {
                                    ...current.entries,
                                    [kind]: current.entries[kind].filter((_, at) => at !== index),
                                  },
                                }))
                                setEntryEdit(null)
                              }}
                            >
                              <X className="size-3" aria-hidden="true" />
                            </button>
                          </span>
                        )
                      })}
                    </div>
                  )}
                  <div className="flex flex-wrap gap-1.5">
                    <EnvironmentCombobox
                      id={`apiker-condition-${kind}`}
                      value={condition.drafts[kind].name}
                      options={environmentNames}
                      placeholder="Environment name"
                      onChange={(name) => setCondition((current) => current && ({
                        ...current,
                        drafts: { ...current.drafts, [kind]: { ...current.drafts[kind], name } },
                      }))}
                      onEnter={() => addConditionEntry(kind)}
                    />
                    <Select
                      value={condition.drafts[kind].mode}
                      onValueChange={(mode) => setCondition((current) => current && ({
                        ...current,
                        drafts: { ...current.drafts, [kind]: { ...current.drafts[kind], mode: mode as MatchMode } },
                      }))}
                    >
                      <SelectTrigger className="w-36 cursor-pointer" aria-label="Match mode">
                        <SelectValue>
                          {() => MATCH_MODES.find((option) => option.value === condition.drafts[kind].mode)?.label ?? "Exact match"}
                        </SelectValue>
                      </SelectTrigger>
                      <SelectContent>
                        {MATCH_MODES.map((option) => (
                          <SelectItem key={option.value} value={option.value} className="cursor-pointer">
                            {option.label}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <Button
                      type="button"
                      variant="outline"
                      className="cursor-pointer"
                      disabled={condition.drafts[kind].name.trim().length === 0}
                      onClick={() => addConditionEntry(kind)}
                    >
                      Add
                    </Button>
                  </div>
                </div>
              ))}
              {conditionNote && <p className="text-xs text-amber-600 dark:text-amber-400">{conditionNote}</p>}
              <p className="text-xs text-muted-foreground">
                Names are matched ignoring case. Exact match needs the whole name; Starts with,
                Ends with and Contains match part of it - for example Ends with {'"'}Internal{'"'}
                covers {'"'}develop Internal{'"'} too.
              </p>
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" className="cursor-pointer" onClick={() => { setCondition(null); setEntryEdit(null) }}>
                Cancel
              </Button>
              <Button
                type="button"
                className="cursor-pointer"
                onClick={() => {
                  change(condition.key, { onlyIn: condition.entries.only, exceptIn: condition.entries.except })
                  setCondition(null)
                  setEntryEdit(null)
                }}
              >
                Apply
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
      )}
    </div>
  )
}
