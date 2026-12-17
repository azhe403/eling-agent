"use client"

import { Copy, LoaderCircle, Pencil, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"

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
  /** Opens the rename dialog for this preset. */
  onRename: (preset: ApikerPreset) => void
  /** Opens the duplicate dialog for this preset. */
  onDuplicate: (preset: ApikerPreset) => void
}

/** Presets are direct children of the request they belong to, never separate requests. */
export function PresetList({ presets, indent, runningIds, onOpen, onDelete, onRename, onDuplicate }: Props) {
  if (presets.length === 0) return null

  return (
    <div className="flex flex-col gap-1">
      {presets.map((preset) => (
        <div key={preset.id} className="group/preset flex items-center rounded-md" style={{ paddingLeft: indent }}>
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
            title={`Duplicate preset ${preset.name}`}
            aria-label={`Duplicate preset ${preset.name}`}
            onClick={() => onDuplicate(preset)}
          >
            <Copy className="size-3" aria-hidden="true" />
          </Button>
          <Button
            variant="ghost"
            size="icon-sm"
            className="shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/preset:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
            title={`Rename preset ${preset.name}`}
            aria-label={`Rename preset ${preset.name}`}
            onClick={() => onRename(preset)}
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
        </div>
      ))}
    </div>
  )
}
