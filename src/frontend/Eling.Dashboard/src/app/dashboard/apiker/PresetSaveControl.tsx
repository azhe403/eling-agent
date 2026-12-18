"use client"

import { useState } from "react"
import { BookmarkPlus, Ellipsis, Pencil, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

import { NameDialog } from "./NameDialog"

/** Lives on the request row, revealed by hover/focus, never as a tree child. */
export function PresetSaveControl({ onSave, onDelete, onRename, takenNames = [] }: {
  onSave: (name: string) => void
  onDelete: () => void
  /** Shows the rename dialog on the row; absent hides the menu item. */
  onRename?: () => void
  /** The presets of this request, so the create dialog can refuse a taken name. */
  takenNames?: string[]
}) {
  const [naming, setNaming] = useState(false)

  // The first free "Preset N": a sensible default the dialog starts selected.
  const defaultName = (() => {
    const used = new Set(takenNames.map((name) => name.toLowerCase()))
    let number = takenNames.length + 1
    while (used.has(`preset ${number}`.toLowerCase())) number++
    return `Preset ${number}`
  })()

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger
          render={<Button variant="ghost" size="icon-sm" />}
          className="size-6 shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/request:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
          title="Request actions"
          aria-label="Request actions"
          onClick={(e) => e.stopPropagation()}
        >
          <Ellipsis className="size-3" aria-hidden="true" />
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-40" onClick={(e) => e.stopPropagation()}>
          <DropdownMenuItem className="cursor-pointer" onClick={(e) => { e.stopPropagation(); setNaming(true) }}>
            <BookmarkPlus aria-hidden="true" /> Create preset
          </DropdownMenuItem>
          {onRename && (
            <DropdownMenuItem className="cursor-pointer" onClick={(e) => { e.stopPropagation(); onRename() }}>
              <Pencil aria-hidden="true" /> Rename
            </DropdownMenuItem>
          )}
          <DropdownMenuItem variant="destructive" className="cursor-pointer" onClick={(e) => { e.stopPropagation(); onDelete() }}>
            <Trash2 aria-hidden="true" /> Delete
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>
      {naming && (
        <NameDialog
          inputId="apiker-preset-create"
          title="Create preset"
          description="Saves the request's current inputs under this name."
          initialName={defaultName}
          takenNames={takenNames}
          takenMessage="A preset with that name already exists"
          confirmLabel="Create"
          onCancel={() => setNaming(false)}
          onConfirm={(name) => { setNaming(false); onSave(name) }}
        />
      )}
    </>
  )
}
