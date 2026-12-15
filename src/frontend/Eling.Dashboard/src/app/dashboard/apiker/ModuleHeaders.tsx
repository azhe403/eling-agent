"use client"

import { useEffect, useState } from "react"
import { Ellipsis, Filter, Plus, Trash2, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

import { apikerApi, type ApikerHeaderResolution, type ApikerModule } from "./apiker-client"
import { CodeEditor } from "./CodeEditor"
import { conditionLabel, draftIsDirty, draftToHeaders, headerValueHasLineBreak, headersToDraft, type ConditionEntry, type HeaderDraft, type InheritedGroup } from "./header-text"

type Props = {
  module: ApikerModule
  /** What the ancestors already send, outermost first. */
  inherited: InheritedGroup[]
  /** The active environment, whose conditions decide what is sent. */
  environmentName: string | null
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

type EditableHeader = HeaderDraft & { key: string }
type ValueEdit = { key: string; value: string; failure: string | null }
type ConditionEdit = {
  key: string
  entries: { only: ConditionEntry[]; except: ConditionEntry[] }
  drafts: { only: string; except: string }
}

/** Remounted after each save, so the rows start from the stored headers. */
export function ModuleHeaders({ module, inherited, environmentName, onChanged, onDirtyChange }: Props) {
  const [rows, setRows] = useState<EditableHeader[]>(() =>
    headersToDraft(module.headers).map((header, index) => ({ ...header, key: `header-${index}` })))
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)
  const [edit, setEdit] = useState<ValueEdit | null>(null)
  const [condition, setCondition] = useState<ConditionEdit | null>(null)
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
  const addConditionEntry = (kind: "only" | "except") =>
    setCondition((current) => {
      if (!current) return current
      const name = current.drafts[kind].trim()
      if (!name) return current
      const exists = current.entries[kind].some((entry) => entry.name.toLowerCase() === name.toLowerCase())
      return {
        ...current,
        entries: exists
          ? current.entries
          : { ...current.entries, [kind]: [...current.entries[kind], { name, contains: false }] },
        drafts: { ...current.drafts, [kind]: "" },
      }
    })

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
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    className={`cursor-pointer gap-1 px-1.5 font-mono text-xs ${
                      row.onlyIn || row.exceptIn ? "text-foreground" : "text-muted-foreground"}`}
                    title="Environment condition"
                    aria-label={`Condition for header ${row.name || "unnamed"}`}
                    onClick={() => setCondition({
                      key: row.key,
                      entries: { only: row.onlyIn ?? [], except: row.exceptIn ?? [] },
                      drafts: { only: "", except: "" },
                    })}
                  >
                    <Filter className="size-3" aria-hidden="true" />
                    {conditionLabel({ onlyInEnvironments: row.onlyIn, exceptInEnvironments: row.exceptIn }) ?? "always"}
                  </Button>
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
        <Button type="submit" className="mt-1 cursor-pointer justify-self-end" disabled={saving || !dirty}>
          {saving ? "Saving" : "Save"}
        </Button>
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
        <Dialog open onOpenChange={(open) => { if (!open) setCondition(null) }}>
          <DialogContent className="sm:max-w-md">
            <DialogHeader>
              <DialogTitle>Header condition</DialogTitle>
              <DialogDescription>
                Restrict this header to some environments, or keep it out of others. An entry
                matches the environment name exactly unless switched to contains
                (case-insensitive). Exclusions win.
              </DialogDescription>
            </DialogHeader>
            <div className="grid gap-4">
              {(["only", "except"] as const).map((kind) => (
                <div key={kind} className="grid gap-1.5">
                  <Label htmlFor={`apiker-condition-${kind}`} className="text-xs font-normal text-muted-foreground">
                    {kind === "only" ? "Only in" : "Except in"}
                  </Label>
                  {condition.entries[kind].length > 0 && (
                    <div className="flex flex-wrap gap-1">
                      {condition.entries[kind].map((entry, index) => (
                        <span key={`${entry.name}:${index}`} className="flex items-center gap-1 rounded-md border px-1.5 py-0.5 font-mono text-xs">
                          {entry.name}
                          <button
                            type="button"
                            className="cursor-pointer text-muted-foreground hover:text-foreground"
                            title="Switch between exact and contains"
                            aria-label={`Match ${entry.name} ${entry.contains ? "exactly" : "by contains"}`}
                            onClick={() => setCondition((current) => current && ({
                              ...current,
                              entries: {
                                ...current.entries,
                                [kind]: current.entries[kind].map((item, at) =>
                                  at === index ? { ...item, contains: !item.contains } : item),
                              },
                            }))}
                          >
                            {entry.contains ? "contains" : "exact"}
                          </button>
                          <button
                            type="button"
                            className="cursor-pointer text-muted-foreground hover:text-destructive"
                            aria-label={`Remove ${entry.name}`}
                            onClick={() => setCondition((current) => current && ({
                              ...current,
                              entries: {
                                ...current.entries,
                                [kind]: current.entries[kind].filter((_, at) => at !== index),
                              },
                            }))}
                          >
                            <X className="size-3" aria-hidden="true" />
                          </button>
                        </span>
                      ))}
                    </div>
                  )}
                  <div className="flex gap-1.5">
                    <Input
                      id={`apiker-condition-${kind}`}
                      value={condition.drafts[kind]}
                      placeholder="Staging"
                      className="h-8"
                      onChange={(e) => setCondition((current) => current && ({
                        ...current,
                        drafts: { ...current.drafts, [kind]: e.target.value },
                      }))}
                      onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); addConditionEntry(kind) } }}
                    />
                    <Button
                      type="button"
                      variant="outline"
                      className="cursor-pointer"
                      disabled={condition.drafts[kind].trim().length === 0}
                      onClick={() => addConditionEntry(kind)}
                    >
                      Add
                    </Button>
                  </div>
                </div>
              ))}
              <p className="text-xs text-muted-foreground">
                Entries match by exact name by default; contains lets &apos;Internal&apos; match
                &apos;develop Internal&apos; too.
              </p>
            </div>
            <DialogFooter>
              <Button type="button" variant="outline" className="cursor-pointer" onClick={() => setCondition(null)}>
                Cancel
              </Button>
              <Button
                type="button"
                className="cursor-pointer"
                onClick={() => {
                  change(condition.key, { onlyIn: condition.entries.only, exceptIn: condition.entries.except })
                  setCondition(null)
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
