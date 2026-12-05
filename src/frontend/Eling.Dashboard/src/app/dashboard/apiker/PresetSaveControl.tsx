"use client"

import { useState } from "react"
import { BookmarkPlus } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

/** Lives on the request row, revealed by hover/focus, never as a tree child. */
export function PresetSaveControl({ onSave }: { onSave: (name: string) => void }) {
  const [open, setOpen] = useState(false)
  const [name, setName] = useState("")

  const commit = () => {
    const trimmed = name.trim()
    setOpen(false)
    setName("")
    if (trimmed) onSave(trimmed)
  }

  if (open) {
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
            if (e.key === "Escape") { setOpen(false); setName("") }
          }}
        />
        <Button variant="ghost" size="icon-sm" className="size-6 shrink-0" title="Save preset" onClick={commit}>
          <BookmarkPlus className="size-3" aria-hidden="true" />
        </Button>
      </span>
    )
  }

  return (
    <Button
      variant="ghost"
      size="icon-sm"
      className="size-6 shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/request:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
      title="Save current inputs as a preset"
      aria-label="Save preset"
      onClick={(e) => { e.stopPropagation(); setOpen(true) }}
    >
      <BookmarkPlus className="size-3" aria-hidden="true" />
    </Button>
  )
}
