"use client"

import { useEffect, useState } from "react"
import { Ellipsis, Plus, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"

import { apikerApi, type ApikerModule } from "./apiker-client"
import { CodeEditor } from "./CodeEditor"
import { draftIsDirty, draftToHeaders, headerValueHasLineBreak, headersToDraft, type HeaderDraft, type InheritedGroup } from "./header-text"

type Props = {
  module: ApikerModule
  /** What the ancestors already send, outermost first. */
  inherited: InheritedGroup[]
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

type EditableHeader = HeaderDraft & { key: string }
type ValueEdit = { key: string; value: string; failure: string | null }

/** Remounted after each save, so the rows start from the stored headers. */
export function ModuleHeaders({ module, inherited, onChanged, onDirtyChange }: Props) {
  const [rows, setRows] = useState<EditableHeader[]>(() =>
    headersToDraft(module.headers).map((header, index) => ({ ...header, key: `header-${index}` })))
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)
  const [edit, setEdit] = useState<ValueEdit | null>(null)

  const dirty = draftIsDirty(module.headers, rows)
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const newKey = () => `header-${crypto.randomUUID()}`

  const change = (key: string, patch: Partial<HeaderDraft>) => {
    setFailure(null)
    setRows((prev) => prev.map((row) => (row.key === key ? { ...row, ...patch } : row)))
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
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      )}

      <form className="flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); void save() }}>
        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        <p className="text-sm font-medium">This module</p>

        {rows.length > 0 && (
          <div className="grid grid-cols-[auto_minmax(0,1fr)_minmax(0,1.5fr)_auto] gap-2">
            <span />
            <Label className="text-xs font-normal text-muted-foreground">Name</Label>
            <Label className="text-xs font-normal text-muted-foreground">Value</Label>
            <span />
            {rows.map((row) => (
              <div key={row.key} className="col-span-4 grid grid-cols-subgrid items-center gap-2">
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
    </div>
  )
}
