"use client"

import { useEffect, useState } from "react"
import { Plus } from "lucide-react"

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


import { apikerApi, type ApikerEnvironment } from "./apiker-client"
import { EnvironmentForm, type EnvironmentDraft } from "./EnvironmentForm"
import type { EffectiveEnvironment } from "./environments"

// Environment ids are generated with an "env-" prefix, so this cannot collide.
const NEW = "new"

type Props = {
  moduleId: string
  /** The module's own environments; inherited ones are edited on their owner. */
  environments: ApikerEnvironment[]
  effective: EffectiveEnvironment | null
  /** Name of the ancestor that owns the effective environment, when inherited. */
  inheritedFrom: string | null
  onChanged: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

/** The list on the left picks what the form on the right edits. */
export function ModuleEnvironments({
  moduleId,
  environments,
  effective,
  inheritedFrom,
  onChanged,
  onDirtyChange,
}: Props) {
  const [selectedId, setSelectedId] = useState(
    () => (environments.find((e) => e.isDefault) ?? environments[0])?.id ?? NEW)
  const [dirty, setDirty] = useState(false)
  /** What to do once the user agrees to drop unsaved edits. */
  const [pending, setPending] = useState<(() => void) | null>(null)
  const [deleting, setDeleting] = useState<ApikerEnvironment | null>(null)
  const [busy, setBusy] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)

  const selected = environments.find((e) => e.id === selectedId) ?? null

  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const unlessDirty = (action: () => void) => {
    if (dirty) setPending(() => action)
    else action()
  }

  const show = (id: string) => {
    setSelectedId(id)
    setDirty(false)
    setFailure(null)
  }

  /** Saves the whole list, then shows the given entry. Edits stay on screen if it fails. */
  const persist = async (next: ApikerEnvironment[], showId: string) => {
    setBusy(true)
    setFailure(null)
    try {
      await apikerApi.saveEnvironments(moduleId, next)
      await onChanged()
      show(showId)
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Failed to save environments")
    } finally {
      setBusy(false)
    }
  }

  const save = (draft: EnvironmentDraft) => {
    const now = new Date().toISOString()
    const edited: ApikerEnvironment = {
      ...draft,
      id: selected?.id ?? `env-${crypto.randomUUID().replaceAll("-", "").slice(0, 12)}`,
      moduleId,
      createdAt: selected?.createdAt ?? now,
      updatedAt: now,
    }
    const others = draft.isDefault ? environments.map((e) => ({ ...e, isDefault: false })) : environments
    const next = selected ? others.map((e) => (e.id === edited.id ? edited : e)) : [...others, edited]
    void persist(next, edited.id)
  }

  const remove = (target: ApikerEnvironment) => {
    const next = environments.filter((e) => e.id !== target.id)
    void persist(next, (next.find((e) => e.isDefault) ?? next[0])?.id ?? NEW)
  }

  const note = environments.length > 0
    ? "The base URL is put in front of each relative request path."
    : effective
      ? `This module uses ${effective.environment.name} from ${inheritedFrom ?? "a parent module"}: ${
          effective.environment.baseUrl}. Add an environment to override it.`
      : "No base URL yet. Requests with a relative path cannot run until you add an environment here or on a parent module."

  return (
    <div className="@container flex flex-col gap-3">
      <p className="text-sm text-muted-foreground wrap-anywhere">{note}</p>

      <div className="flex flex-col gap-4 @lg:flex-row">
        <nav
          aria-label="Environments"
          className="flex max-h-40 shrink-0 flex-col gap-1 overflow-y-auto border-b pb-3 @lg:max-h-96 @lg:w-56 @lg:border-r @lg:border-b-0 @lg:pr-3 @lg:pb-0"
        >
            {environments.map((env) => (
              <Button
                key={env.id}
                variant={selected?.id === env.id ? "secondary" : "ghost"}
                className="w-full shrink-0 cursor-pointer justify-start gap-2 font-normal"
                aria-current={selected?.id === env.id ? "true" : undefined}
                title={env.name}
                disabled={busy}
                onClick={() => { if (selected?.id !== env.id) unlessDirty(() => show(env.id)) }}
              >
                <span className="truncate">{env.name}</span>
                {env.isDefault && <span className="ml-auto text-xs text-muted-foreground">default</span>}
              </Button>
            ))}
            <Button
              variant={selected === null ? "secondary" : "ghost"}
              className="w-full shrink-0 cursor-pointer justify-start gap-2 font-normal text-muted-foreground"
              aria-current={selected === null ? "true" : undefined}
              disabled={busy}
              onClick={() => { if (selected !== null) unlessDirty(() => show(NEW)) }}
            >
              <Plus aria-hidden="true" />
              New environment
            </Button>
          </nav>

          <EnvironmentForm
            key={selected ? `${selected.id}:${selected.updatedAt}:${selected.isDefault}` : NEW}
            idPrefix={`apiker-env-${moduleId}`}
            environment={selected}
            isFirst={environments.length === 0}
            busy={busy}
            failure={failure}
            onDirtyChange={setDirty}
            onSave={save}
            onDelete={selected ? () => setDeleting(selected) : undefined}
          />
        </div>

        <AlertDialog open={deleting !== null} onOpenChange={(open) => { if (!open) setDeleting(null) }}>
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>Delete environment {deleting?.name}?</AlertDialogTitle>
              <AlertDialogDescription>
                Its base URL and headers are removed. Child modules that inherit it lose them too.
              </AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel className="cursor-pointer">Cancel</AlertDialogCancel>
              <AlertDialogAction
                className="cursor-pointer"
                onClick={() => {
                  const target = deleting
                  setDeleting(null)
                  if (target) remove(target)
                }}
              >
                Delete
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>

        <AlertDialog open={pending !== null} onOpenChange={(open) => { if (!open) setPending(null) }}>
          <AlertDialogContent>
            <AlertDialogHeader>
              <AlertDialogTitle>Discard unsaved changes?</AlertDialogTitle>
              <AlertDialogDescription>Your edits to this environment have not been saved.</AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel className="cursor-pointer">Keep editing</AlertDialogCancel>
              <AlertDialogAction
                className="cursor-pointer"
                onClick={() => {
                  const action = pending
                  setPending(null)
                  action?.()
                }}
              >
                Discard
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>
    </div>
  )
}
