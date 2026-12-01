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
  onClose: () => void
  onSaved: () => Promise<void>
}

/** Mounted only while open, so the fields always start from the current module. */
export function EditModuleDialog({ module, tree, onClose, onSaved }: Props) {
  const [name, setName] = useState(module.name)
  const [parentId, setParentId] = useState(module.parentId)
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
      await apikerApi.updateModule(module.id, name.trim(), parentId, description.trim() || null)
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
          <Label htmlFor="apiker-edit-module-name" className="text-xs font-normal text-muted-foreground">Name</Label>
          <Input id="apiker-edit-module-name" value={name} onChange={(e) => setName(e.target.value)} />
          <Label htmlFor="apiker-edit-module-parent" className="text-xs font-normal text-muted-foreground">Parent</Label>
          <ParentSelect
            id="apiker-edit-module-parent"
            options={parentOptions(tree, module.id)}
            value={parentId}
            onChange={setParentId}
          />
          <Label htmlFor="apiker-edit-module-description" className="text-xs font-normal text-muted-foreground">
            Description (optional)
          </Label>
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
