"use client"

import { useState } from "react"
import { Check, LoaderCircle, Pencil, Trash2, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

import type { ApikerPreset } from "./apiker-client"
import { childTabId } from "./tabs-state"

type Props = {
  presets: ApikerPreset[]
  /** Left padding of the owning request row, plus one indent. */
  indent: number
  /** Tab ids with a run in flight; a preset row shows a spinner for its sub tab. */
  runningIds: ReadonlySet<string>
  onOpen: (preset: ApikerPreset) => void
  onDelete: (preset: ApikerPreset) => void
  /** Saves a new preset name; the server trims it. */
  onRename: (preset: ApikerPreset, name: string) => void
}

/** Presets are direct children of the request they belong to, never separate requests. */
export function PresetList({ presets, indent, runningIds, onOpen, onDelete, onRename }: Props) {
  // The preset row being renamed, one at a time.
  const [editing, setEditing] = useState<{ id: string; value: string } | null>(null)

  const commit = (preset: ApikerPreset) => {
    const name = editing?.value.trim() ?? ""
    if (!name) return
    setEditing(null)
    onRename(preset, name)
  }

  if (presets.length === 0) return null

  return (
    <div className="flex flex-col gap-1">
      {presets.map((preset) => (
        <div key={preset.id} className="group/preset flex items-center rounded-md" style={{ paddingLeft: indent }}>
          {editing?.id === preset.id ? (
            <>
              <Input
                autoFocus
                value={editing.value}
                aria-label={`New name for ${preset.name}`}
                className="h-6 min-w-0 flex-1 text-xs"
                onChange={(e) => setEditing({ id: preset.id, value: e.target.value })}
                onKeyDown={(e) => {
                  if (e.key === "Escape") setEditing(null)
                  if (e.key === "Enter") { e.preventDefault(); commit(preset) }
                }}
              />
              <Button
                variant="ghost"
                size="icon-sm"
                className="size-6 shrink-0 cursor-pointer"
                title="Save name"
                aria-label="Save preset name"
                disabled={!editing.value.trim()}
                onClick={() => commit(preset)}
              >
                <Check className="size-3" aria-hidden="true" />
              </Button>
              <Button
                variant="ghost"
                size="icon-sm"
                className="size-6 shrink-0 cursor-pointer"
                title="Cancel"
                aria-label="Cancel preset rename"
                onClick={() => setEditing(null)}
              >
                <X className="size-3" aria-hidden="true" />
              </Button>
            </>
          ) : (
            <>
              <Button
                variant="ghost"
                size="xs"
                className="min-w-0 flex-1 cursor-pointer justify-start font-normal text-muted-foreground"
                title={`Apply preset ${preset.name}`}
                onClick={() => onOpen(preset)}
              >
                <span className="truncate">{preset.name}</span>
                {runningIds.has(childTabId(preset.requestId, preset.id)) && (
                  <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
                )}
              </Button>
              <Button
                variant="ghost"
                size="icon-sm"
                className="shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/preset:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
                title={`Rename preset ${preset.name}`}
                aria-label={`Rename preset ${preset.name}`}
                onClick={() => setEditing({ id: preset.id, value: preset.name })}
              >
                <Pencil className="size-3" aria-hidden="true" />
              </Button>
              <Button
                variant="ghost"
                size="icon-sm"
                className="shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/preset:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
                title={`Delete preset ${preset.name}`}
                aria-label={`Delete preset ${preset.name}`}
                onClick={() => onDelete(preset)}
              >
                <Trash2 className="size-3" aria-hidden="true" />
              </Button>
            </>
          )}
        </div>
      ))}
    </div>
  )
}
