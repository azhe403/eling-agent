"use client"

import { useEffect, useState } from "react"

import { Button } from "@/components/ui/button"
import { Label } from "@/components/ui/label"
import { Textarea } from "@/components/ui/textarea"

import { apikerApi, type ApikerModule } from "./apiker-client"
import { formatHeaders, parseHeaders, type InheritedGroup } from "./header-text"

type Props = {
  module: ApikerModule
  /** What the ancestors already send, outermost first. */
  inherited: InheritedGroup[]
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

/** Remounted after each save, so the text starts from the stored headers. */
export function ModuleHeaders({ module, inherited, onChanged, onDirtyChange }: Props) {
  const stored = formatHeaders(module.headers)
  const [text, setText] = useState(stored)
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)

  const dirty = text !== stored
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const save = async () => {
    const headers = parseHeaders(text)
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

  const id = `apiker-headers-${module.id}`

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
                    <span className={`wrap-anywhere ${header.replaced ? "text-muted-foreground line-through" : ""}`}>
                      {header.name}: {header.value}
                    </span>
                    {header.replaced && <span className="ml-2 text-muted-foreground">replaced here</span>}
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      )}

      <form className="grid gap-2" onSubmit={(e) => { e.preventDefault(); void save() }}>
        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        <Label htmlFor={id} className="text-sm font-medium">This module</Label>
        <Textarea
          id={id}
          rows={6}
          spellCheck={false}
          className="font-mono md:text-xs"
          placeholder="X-User-Info: …"
          value={text}
          onChange={(e) => setText(e.target.value)}
        />
        <p className="text-xs text-muted-foreground">
          One &quot;Name: value&quot; per line. Values are stored as plain text, so keep long-lived secrets out of them.
        </p>
        <Button type="submit" className="mt-1 cursor-pointer justify-self-end" disabled={saving || !dirty}>
          {saving ? "Saving" : "Save"}
        </Button>
      </form>
    </div>
  )
}
