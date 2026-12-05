"use client"

import { Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"

import type { ApikerPreset } from "./apiker-client"

type Props = {
  presets: ApikerPreset[]
  /** Left padding of the owning request row, plus one indent. */
  indent: number
  onApply: (preset: ApikerPreset) => void
  onDelete: (preset: ApikerPreset) => void
}

/** Presets are direct children of the request they belong to, never separate requests. */
export function PresetList({ presets, indent, onApply, onDelete }: Props) {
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
            onClick={() => onApply(preset)}
          >
            <span className="truncate">{preset.name}</span>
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
