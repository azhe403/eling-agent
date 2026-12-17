"use client"

import { Copy, Ellipsis, LoaderCircle, Pencil, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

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

/**
 * Presets are direct children of the request they belong to, never separate
 * requests. One kebab owns every row action - rename, duplicate, delete - the
 * same menu shape as the module row's actions.
 */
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
          <DropdownMenu>
            <DropdownMenuTrigger
              render={<Button variant="ghost" size="icon-sm" />}
              className="size-6 shrink-0 cursor-pointer text-muted-foreground"
              title="Preset actions"
              aria-label="Preset actions"
            >
              <Ellipsis className="size-3" aria-hidden="true" />
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end" className="w-40">
              <DropdownMenuItem className="cursor-pointer" onClick={() => onRename(preset)}>
                <Pencil aria-hidden="true" /> Rename
              </DropdownMenuItem>
              <DropdownMenuItem className="cursor-pointer" onClick={() => onDuplicate(preset)}>
                <Copy aria-hidden="true" /> Duplicate
              </DropdownMenuItem>
              <DropdownMenuItem variant="destructive" className="cursor-pointer" onClick={() => onDelete(preset)}>
                <Trash2 aria-hidden="true" /> Delete
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>
        </div>
      ))}
    </div>
  )
}
