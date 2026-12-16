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

import { apikerApi, type ApikerModule, type ApikerNode } from "./apiker-client"
import { ParentSelect, type ParentOption } from "./ParentSelect"

// A module cannot move under itself or its own subtree, so that branch is left out.
function parentOptions(nodes: ApikerNode[], excludedId: string, depth = 0): ParentOption[] {
  return nodes.flatMap((node) =>
    node.id === excludedId
      ? []
      : [{ id: node.id, name: node.name, depth }, ...parentOptions(node.children, excludedId, depth + 1)])
}

type Props = {
  module: ApikerModule
  tree: ApikerNode[]
  /** What deleting takes with it, besides the module itself. */
  childCount: number
  endpointCount: number
  onChanged: () => Promise<void>
  onDelete: () => Promise<void>
  onDirtyChange: (dirty: boolean) => void
}

/** Remounted after each save, so the fields start from the stored module. */
export function ModuleGeneral({ module, tree, childCount, endpointCount, onChanged, onDelete, onDirtyChange }: Props) {
  const [name, setName] = useState(module.name)
  const [parentId, setParentId] = useState(module.parentId)
  const [description, setDescription] = useState(module.description ?? "")
  const [saving, setSaving] = useState(false)
  const [confirming, setConfirming] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)

  const dirty = name !== module.name || parentId !== module.parentId
    || description !== (module.description ?? "")

  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  const attempt = async (action: () => Promise<unknown>, fallback: string) => {
    setSaving(true)
    setFailure(null)
    try {
      await action()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : fallback)
    } finally {
      setSaving(false)
    }
  }

  const save = () => {
    if (!name.trim()) return setFailure("Name is required")
    void attempt(async () => {
      await apikerApi.updateModule(module.id, name.trim(), parentId, description.trim() || null)
      await onChanged()
    }, "Failed to save the module")
  }

  const id = `apiker-module-${module.id}`

  // Discards local edits and returns the fields to the stored module.
  const cancel = () => {
    setName(module.name)
    setParentId(module.parentId)
    setDescription(module.description ?? "")
    setFailure(null)
  }

  return (
    <div className="flex max-w-xl flex-col gap-6">
      <form className="grid gap-2" onSubmit={(e) => { e.preventDefault(); save() }}>
        {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
        <Label htmlFor={`${id}-name`} className="text-xs font-normal text-muted-foreground">Name</Label>
        <Input id={`${id}-name`} value={name} onChange={(e) => setName(e.target.value)} />
        <Label htmlFor={`${id}-parent`} className="text-xs font-normal text-muted-foreground">Parent</Label>
        <ParentSelect
          id={`${id}-parent`}
          options={parentOptions(tree, module.id)}
          value={parentId}
          onChange={setParentId}
        />
        <p className="text-xs text-muted-foreground">
          Moving takes the child modules along. Environments inherited from a parent follow the new parent.
        </p>
        <Label htmlFor={`${id}-description`} className="text-xs font-normal text-muted-foreground">
          Description (optional)
        </Label>
        <Input id={`${id}-description`} value={description} onChange={(e) => setDescription(e.target.value)} />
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

      <div className="flex flex-wrap items-center justify-between gap-2 border-t pt-4">
        <p className="min-w-0 flex-1 basis-48 text-xs text-muted-foreground">
          Deleting also removes everything inside this module. It cannot be undone.
        </p>
        <Button
          variant="destructive"
          className="cursor-pointer"
          disabled={saving}
          onClick={() => setConfirming(true)}
        >
          Delete module
        </Button>
      </div>

      <AlertDialog open={confirming} onOpenChange={setConfirming}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete module {module.name}?</AlertDialogTitle>
            <AlertDialogDescription>
              This removes {childCount} child {childCount === 1 ? "module" : "modules"} and{" "}
              {endpointCount} {endpointCount === 1 ? "endpoint" : "endpoints"}, with their environments
              and OpenAPI sources.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer">Cancel</AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer"
              onClick={() => { setConfirming(false); void attempt(onDelete, "Failed to delete the module") }}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
