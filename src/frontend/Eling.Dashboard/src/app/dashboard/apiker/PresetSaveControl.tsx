"use client"

import { useState } from "react"
import { BookmarkPlus, Ellipsis, Pencil, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"
import { Input } from "@/components/ui/input"

/** Lives on the request row, revealed by hover/focus, never as a tree child. */
export function PresetSaveControl({ onSave, onDelete, onRename }: {
  onSave: (name: string) => void
  onDelete: () => void
  /** Shows the inline rename input on the row; absent hides the menu item. */
  onRename?: () => void
}) {
  const [naming, setNaming] = useState(false)
  const [name, setName] = useState("")

  const commit = () => {
    const trimmed = name.trim()
    setNaming(false)
    setName("")
    if (trimmed) onSave(trimmed)
  }

  if (naming) {
    return (
      <span className="flex shrink-0 items-center gap-1 opacity-100" onClick={(e) => e.stopPropagation()}>
        <Input
          autoFocus
          value={name}
          placeholder="Preset name"
          className="h-6 w-28 text-xs"
          onChange={(e) => setName(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") commit()
            if (e.key === "Escape") { setNaming(false); setName("") }
          }}
        />
        <Button variant="ghost" size="icon-sm" className="size-6 shrink-0 cursor-pointer" title="Save preset" aria-label="Save preset" onClick={commit}>
          <BookmarkPlus className="size-3" aria-hidden="true" />
        </Button>
      </span>
    )
  }

  return (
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
  )
}
