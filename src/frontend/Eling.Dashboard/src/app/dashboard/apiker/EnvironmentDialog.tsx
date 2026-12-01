"use client"

import { useState } from "react"

import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"

import type { ApikerEnvironment, ApikerHeader } from "./apiker-client"

/** One "Name: value" per line; the value may itself contain colons. */
function parseHeaders(text: string): ApikerHeader[] | string {
  const headers: ApikerHeader[] = []
  for (const line of text.split("\n").map((l) => l.trim()).filter(Boolean)) {
    const at = line.indexOf(":")
    if (at <= 0) return `Header line needs the form "Name: value": ${line}`
    headers.push({ name: line.slice(0, at).trim(), value: line.slice(at + 1).trim() })
  }
  return headers
}

type Props = {
  moduleId: string
  /** Null when adding. */
  environment: ApikerEnvironment | null
  environments: ApikerEnvironment[]
  onClose: () => void
  onSave: (next: ApikerEnvironment[]) => Promise<void>
}

/** Mounted only while open, so the fields always start from the chosen environment. */
export function EnvironmentDialog({ moduleId, environment, environments, onClose, onSave }: Props) {
  const [name, setName] = useState(environment?.name ?? "")
  const [baseUrl, setBaseUrl] = useState(environment?.baseUrl ?? "")
  const [headerText, setHeaderText] = useState(
    environment?.headers.map((h) => `${h.name}: ${h.value}`).join("\n") ?? "")
  const [isDefault, setIsDefault] = useState(environment?.isDefault ?? environments.length === 0)
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)

  const submit = async () => {
    const headers = parseHeaders(headerText)
    if (typeof headers === "string") return setFailure(headers)
    if (!name.trim() || !baseUrl.trim()) return setFailure("Name and base URL are required")

    const now = new Date().toISOString()
    const edited: ApikerEnvironment = {
      id: environment?.id ?? `env-${crypto.randomUUID().replaceAll("-", "").slice(0, 12)}`,
      moduleId,
      name: name.trim(),
      baseUrl: baseUrl.trim(),
      headers,
      isDefault,
      createdAt: environment?.createdAt ?? now,
      updatedAt: now,
    }
    const others = environments
      .filter((e) => e.id !== edited.id)
      .map((e) => (isDefault ? { ...e, isDefault: false } : e))
    const next = environment
      ? environments.map((e) => (e.id === edited.id ? edited : (others.find((o) => o.id === e.id) ?? e)))
      : [...others, edited]

    setSaving(true)
    setFailure(null)
    try {
      await onSave(next)
      onClose()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Failed to save the environment")
      setSaving(false)
    }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{environment ? "Edit environment" : "Add environment"}</DialogTitle>
          <DialogDescription>
            The base URL is put in front of each relative request path. Child modules without their own default use it too.
          </DialogDescription>
        </DialogHeader>
        <form id="apiker-environment" className="grid gap-2" onSubmit={(e) => { e.preventDefault(); void submit() }}>
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          <label htmlFor="apiker-env-name" className="text-xs text-muted-foreground">Name</label>
          <Input id="apiker-env-name" value={name} onChange={(e) => setName(e.target.value)} placeholder="dev" />
          <label htmlFor="apiker-env-url" className="text-xs text-muted-foreground">Base URL</label>
          <Input
            id="apiker-env-url"
            value={baseUrl}
            onChange={(e) => setBaseUrl(e.target.value)}
            placeholder="https://api.example.com/v1"
          />
          <label htmlFor="apiker-env-headers" className="text-xs text-muted-foreground">
            Default headers (optional, one &quot;Name: value&quot; per line, stored as plain text)
          </label>
          <textarea
            id="apiker-env-headers"
            rows={3}
            className="rounded-md border bg-background p-2 font-mono text-xs outline-none focus-visible:ring-2 focus-visible:ring-ring"
            value={headerText}
            onChange={(e) => setHeaderText(e.target.value)}
          />
          <label className="flex cursor-pointer items-center gap-2 text-sm">
            <input
              type="checkbox"
              className="size-4 cursor-pointer"
              checked={isDefault}
              // The server keeps one default per module, so it is moved, not cleared.
              disabled={environments.length === 0 || environment?.isDefault === true}
              onChange={(e) => setIsDefault(e.target.checked)}
            />
            Default for this module
          </label>
        </form>
        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onClose}>Cancel</Button>
          <Button type="submit" form="apiker-environment" className="cursor-pointer" disabled={saving}>
            {saving ? "Saving" : "Save"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
