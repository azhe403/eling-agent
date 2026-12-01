"use client"

import { useState } from "react"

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
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"

import { apikerApi, type ApikerEnvironment } from "./apiker-client"
import { EnvironmentDialog } from "./EnvironmentDialog"
import type { EffectiveEnvironment } from "./environments"

type Props = {
  moduleId: string
  moduleName: string
  /** The module's own environments; inherited ones are edited on their owner. */
  environments: ApikerEnvironment[]
  effective: EffectiveEnvironment | null
  /** Name of the ancestor that owns the effective environment, when inherited. */
  inheritedFrom: string | null
  onClose: () => void
  onChanged: () => Promise<void>
}

/** Mounted only while open. The add, edit and delete prompts nest inside it. */
export function BaseUrlDialog({
  moduleId,
  moduleName,
  environments,
  effective,
  inheritedFrom,
  onClose,
  onChanged,
}: Props) {
  const [editing, setEditing] = useState<ApikerEnvironment | "new" | null>(null)
  const [deleting, setDeleting] = useState<ApikerEnvironment | null>(null)
  const [failure, setFailure] = useState<string | null>(null)

  const save = async (next: ApikerEnvironment[]) => {
    await apikerApi.saveEnvironments(moduleId, next)
    await onChanged()
  }

  const attempt = async (next: ApikerEnvironment[]) => {
    setFailure(null)
    try {
      await save(next)
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Failed to save environments")
    }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent className="max-h-[85svh] grid-rows-[auto_minmax(0,1fr)_auto] sm:max-w-2xl">
        <DialogHeader className="pr-8">
          <DialogTitle>Base URL · {moduleName}</DialogTitle>
          <DialogDescription className="break-all">
            {effective
              ? `Default is ${effective.environment.name}: ${effective.environment.baseUrl}${
                  inheritedFrom ? ` (inherited from ${inheritedFrom})` : ""}`
              : "No base URL yet. Requests with a relative path cannot run until you add an environment here or on a parent module."}
          </DialogDescription>
        </DialogHeader>

        <div className="flex flex-col gap-2 overflow-y-auto">
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          {environments.map((env) => (
            <div key={env.id} className="flex flex-wrap items-center gap-2 rounded border px-3 py-2 text-sm">
              <div className="min-w-0 flex-1 basis-48">
                <p className="font-medium">
                  {env.name}
                  {env.isDefault && <span className="ml-2 text-xs text-muted-foreground">default</span>}
                </p>
                <p className="break-all text-xs text-muted-foreground">
                  {env.baseUrl}
                  {env.headers.length > 0 && ` · ${env.headers.length} header(s)`}
                </p>
              </div>
              {!env.isDefault && (
                <Button
                  size="sm"
                  variant="outline"
                  className="cursor-pointer"
                  onClick={() => void attempt(environments.map((e) => ({ ...e, isDefault: e.id === env.id })))}
                >
                  Set default
                </Button>
              )}
              <Button size="sm" variant="outline" className="cursor-pointer" aria-label={`Edit ${env.name}`} onClick={() => setEditing(env)}>
                Edit
              </Button>
              <Button size="sm" variant="outline" className="cursor-pointer" aria-label={`Delete ${env.name}`} onClick={() => setDeleting(env)}>
                Delete
              </Button>
            </div>
          ))}
        </div>

        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onClose}>Close</Button>
          <Button className="cursor-pointer" onClick={() => setEditing("new")}>Add environment</Button>
        </DialogFooter>

        {editing !== null && (
          <EnvironmentDialog
            moduleId={moduleId}
            environment={editing === "new" ? null : editing}
            environments={environments}
            onClose={() => setEditing(null)}
            onSave={save}
          />
        )}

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
                  if (target) void attempt(environments.filter((e) => e.id !== target.id))
                }}
              >
                Delete
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>
      </DialogContent>
    </Dialog>
  )
}
