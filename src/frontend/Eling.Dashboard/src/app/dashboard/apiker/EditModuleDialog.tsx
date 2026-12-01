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

import { apikerApi, type ApikerModule, type ApikerNode } from "./apiker-client"

type Option = { id: string; name: string; depth: number }

// A module cannot move under itself or its own subtree, so that branch is left out.
function parentOptions(nodes: ApikerNode[], excludedId: string, depth = 0): Option[] {
  return nodes.flatMap((node) =>
    node.id === excludedId
      ? []
      : [{ id: node.id, name: node.name, depth }, ...parentOptions(node.children, excludedId, depth + 1)])
}

type Props = {
  module: ApikerModule
  tree: ApikerNode[]
  onClose: () => void
  onSaved: () => Promise<void>
}

/** Mounted only while open, so the fields always start from the current module. */
export function EditModuleDialog({ module, tree, onClose, onSaved }: Props) {
  const [name, setName] = useState(module.name)
  const [parentId, setParentId] = useState(module.parentId ?? "")
  const [description, setDescription] = useState(module.description ?? "")
  const [saving, setSaving] = useState(false)
  const [failure, setFailure] = useState<string | null>(null)

  const save = async () => {
    if (!name.trim()) {
      setFailure("Name is required")
      return
    }
    setSaving(true)
    setFailure(null)
    try {
      await apikerApi.updateModule(module.id, name.trim(), parentId || null, description.trim() || null)
      await onSaved()
      onClose()
    } catch (e) {
      setFailure(e instanceof Error ? e.message : "Failed to save the module")
      setSaving(false)
    }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open) onClose() }}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Edit module</DialogTitle>
          <DialogDescription>
            Moving a module takes its child modules with it. Environments inherited from a parent follow the new parent.
          </DialogDescription>
        </DialogHeader>
        <form
          id="apiker-edit-module"
          className="grid gap-2"
          onSubmit={(e) => { e.preventDefault(); void save() }}
        >
          {failure && <p role="alert" className="text-sm text-destructive">{failure}</p>}
          <label htmlFor="apiker-edit-module-name" className="text-xs text-muted-foreground">Name</label>
          <Input id="apiker-edit-module-name" value={name} onChange={(e) => setName(e.target.value)} />
          <label htmlFor="apiker-edit-module-parent" className="text-xs text-muted-foreground">Parent</label>
          <select
            id="apiker-edit-module-parent"
            className="h-9 cursor-pointer rounded border bg-background p-2 text-sm"
            value={parentId}
            onChange={(e) => setParentId(e.target.value)}
          >
            <option value="">Root</option>
            {parentOptions(tree, module.id).map((option) => (
              <option key={option.id} value={option.id}>
                {"  ".repeat(option.depth)}{option.name}
              </option>
            ))}
          </select>
          <label htmlFor="apiker-edit-module-description" className="text-xs text-muted-foreground">
            Description (optional)
          </label>
          <Input
            id="apiker-edit-module-description"
            value={description}
            onChange={(e) => setDescription(e.target.value)}
          />
        </form>
        <DialogFooter>
          <Button variant="outline" className="cursor-pointer" onClick={onClose}>Cancel</Button>
          <Button type="submit" form="apiker-edit-module" className="cursor-pointer" disabled={saving}>
            {saving ? "Saving" : "Save"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
