"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Textarea } from "@/components/ui/textarea"

import type { ApikerEnvironment, ApikerHeader } from "./apiker-client"
import { formatHeaders, parseHeaders } from "./header-text"


export type EnvironmentDraft = {
  name: string
  baseUrl: string
  headers: ApikerHeader[]
  isDefault: boolean
  /** Only GET, HEAD and OPTIONS may run on this environment. */
  blocksMutations: boolean
}

type Props = {
  /** Keeps field ids unique while several module tabs are mounted. */
  idPrefix: string
  /** Null while creating a new one. */
  environment: ApikerEnvironment | null
  /** True for the module's first environment, which has to be the default. */
  isFirst: boolean
  busy: boolean
  failure: string | null
  onDirtyChange: (dirty: boolean) => void
  onSave: (draft: EnvironmentDraft) => void
  onDelete?: () => void
}

/** Remounted per environment and per save, so fields start from the stored values. */
export function EnvironmentForm({ idPrefix, environment, isFirst, busy, failure, onDirtyChange, onSave, onDelete }: Props) {
  const [initial] = useState(() => ({
    name: environment?.name ?? "",
    baseUrl: environment?.baseUrl ?? "",
    headerText: formatHeaders(environment?.headers),
    isDefault: environment?.isDefault ?? isFirst,
    blocksMutations: environment?.blocksMutations ?? false,
  }))
  const [values, setValues] = useState(initial)
  const [invalid, setInvalid] = useState<string | null>(null)

  const isDirty = (next: typeof initial) =>
    (Object.keys(initial) as Array<keyof typeof initial>).some((key) => next[key] !== initial[key])
  const dirty = isDirty(values)

  const change = (patch: Partial<typeof initial>) => {
    const next = { ...values, ...patch }
    setValues(next)
    setInvalid(null)
    onDirtyChange(isDirty(next))
  }

  const submit = () => {
    const headers = parseHeaders(values.headerText, environment?.headers ?? [])
    if (typeof headers === "string") return setInvalid(headers)
    if (!values.name.trim() || !values.baseUrl.trim()) return setInvalid("Name and base URL are required")
    onSave({ name: values.name.trim(), baseUrl: values.baseUrl.trim(), headers, isDefault: values.isDefault, blocksMutations: values.blocksMutations })
  }

  const message = invalid ?? failure
  // The server keeps one default per module, so it is moved, not cleared.
  const defaultLocked = isFirst || environment?.isDefault === true

  // Discards local edits and returns the fields to the stored values.
  const cancel = () => {
    setValues(initial)
    setInvalid(null)
    onDirtyChange(false)
  }

  return (
    <form className="flex min-w-0 flex-1 flex-col gap-2" onSubmit={(e) => { e.preventDefault(); submit() }}>
      {message && <p role="alert" className="text-sm text-destructive">{message}</p>}
      <Label htmlFor={`${idPrefix}-name`} className="text-xs font-normal text-muted-foreground">Name</Label>
      <Input id={`${idPrefix}-name`} value={values.name} onChange={(e) => change({ name: e.target.value })} placeholder="dev" />
      <Label htmlFor={`${idPrefix}-url`} className="text-xs font-normal text-muted-foreground">Base URL</Label>
      <Input
        id={`${idPrefix}-url`}
        value={values.baseUrl}
        onChange={(e) => change({ baseUrl: e.target.value })}
        placeholder="https://api.example.com/v1"
      />
      <Label htmlFor={`${idPrefix}-headers`} className="text-xs font-normal text-muted-foreground">
        Default headers (optional, one &quot;Name: value&quot; per line, stored as plain text)
      </Label>
      <Textarea
        id={`${idPrefix}-headers`}
        rows={4}
        className="font-mono md:text-xs"
        value={values.headerText}
        onChange={(e) => change({ headerText: e.target.value })}
      />
      <Label className="cursor-pointer font-normal">
        <Checkbox
          className="cursor-pointer"
          checked={values.isDefault}
          disabled={defaultLocked}
          onCheckedChange={(isDefault) => change({ isDefault })}
        />
        Default for this module
      </Label>
      <Label className="cursor-pointer font-normal" title="Refuses every method except GET, HEAD and OPTIONS">
        <Checkbox
          className="cursor-pointer"
          checked={values.blocksMutations}
          onCheckedChange={(blocksMutations) => change({ blocksMutations })}
        />
        Mutation guard - only GET requests can be sent
      </Label>
      <div className="mt-2 flex items-center justify-between gap-2">
        {onDelete ? (
          <Button
            type="button"
            variant="ghost"
            className="cursor-pointer text-destructive hover:text-destructive"
            disabled={busy}
            onClick={onDelete}
          >
            Delete
          </Button>
        ) : <span />}
        <div className="flex items-center gap-2">
          <Button
            type="button"
            variant="outline"
            className="cursor-pointer"
            disabled={busy || !dirty}
            onClick={cancel}
          >
            Cancel
          </Button>
          <Button type="submit" className="cursor-pointer" disabled={busy || (environment !== null && !dirty)}>
            {busy ? "Saving" : "Save"}
          </Button>
        </div>
      </div>
    </form>
  )
}
