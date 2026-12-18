"use client"

import { type DragEvent, useState } from "react"
import { ChevronDown, ChevronRight, Folder, FolderPlus, LoaderCircle } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { loadPageParam, savePageParam } from "@/lib/persisted-state"

import type { ApikerPreset, ApikerScratchEntry } from "./apiker-client"
import { MethodBadge } from "./MethodLabel"
import { PresetList } from "./PresetList"
import { PresetSaveControl } from "./PresetSaveControl"
import { TREE_ROW } from "./RequestTree"
import { buildScratchTree, cleanFolderPath, type ScratchFolder } from "./scratch-tree"

const DRAG_TYPE = "application/x-apiker-scratch"
const INDENT = 12

type Props = {
  entries: ApikerScratchEntry[]
  folders: string[]
  onOpen: (entry: ApikerScratchEntry) => void
  /** An empty folder means the Scratchpad root. */
  onMove: (entryId: string, folder: string) => void
  onCreateFolder: (path: string) => void
  onDeleteEntry: (entry: ApikerScratchEntry) => void
  /** Selecting the header clears the module selection, as it did before. */
  onSelect: () => void
  presetsByRequest: Record<string, ApikerPreset[]>
  /** Tab ids with a run in flight; their rows show a spinner. */
  runningIds: ReadonlySet<string>
  onSavePreset: (requestId: string, name: string) => void
  onOpenPreset: (preset: ApikerPreset) => void
  onDeletePreset: (preset: ApikerPreset) => void
  onRenamePreset: (preset: ApikerPreset) => void
  /** Opens the duplicate dialog for a preset. */
  onDuplicatePreset: (preset: ApikerPreset) => void
}

/** The Scratchpad: collapsible, with folders, and entries that drag between them. */
export function ScratchpadTree({ entries, folders, onOpen, onMove, onCreateFolder, onDeleteEntry, onSelect, presetsByRequest, runningIds, onSavePreset, onOpenPreset, onDeletePreset, onRenamePreset, onDuplicatePreset }: Props) {
  const [collapsed, setCollapsed] = useState(() => loadPageParam("apiker", "scratch-collapsed") === "1")
  const [open, setOpen] = useState<ReadonlySet<string>>(
    () => new Set(loadPageParam("apiker", "scratch-folders")?.split("\n").filter(Boolean) ?? []))
  const [creating, setCreating] = useState<string | null>(null)
  const [dropOn, setDropOn] = useState<string | null>(null)

  const tree = buildScratchTree(entries, folders)

  const remember = (next: ReadonlySet<string>) => {
    setOpen(next)
    savePageParam("apiker", "scratch-folders", [...next].join("\n"))
  }
  const toggleFolder = (path: string) => {
    const next = new Set(open)
    if (!next.delete(path)) next.add(path)
    remember(next)
  }
  const toggleCollapsed = () => {
    const next = !collapsed
    setCollapsed(next)
    savePageParam("apiker", "scratch-collapsed", next ? "1" : null)
  }

  const commitFolder = () => {
    const path = cleanFolderPath(creating ?? "")
    setCreating(null)
    if (!path) return
    onCreateFolder(path)
    // Show the new folder, and the ones above it, so it is not created out of sight.
    const next = new Set(open)
    path.split("/").reduce((acc, part) => {
      const at = acc ? `${acc}/${part}` : part
      next.add(at)
      return at
    }, "")
    remember(next)
    if (collapsed) toggleCollapsed()
  }

  const dropHandlers = (target: string) => ({
    onDragOver: (e: DragEvent) => {
      if (!e.dataTransfer.types.includes(DRAG_TYPE)) return
      e.preventDefault()
      e.dataTransfer.dropEffect = "move"
      if (dropOn !== target) setDropOn(target)
    },
    onDragLeave: () => setDropOn((current) => (current === target ? null : current)),
    onDrop: (e: DragEvent) => {
      const id = e.dataTransfer.getData(DRAG_TYPE)
      setDropOn(null)
      if (!id) return
      e.preventDefault()
      onMove(id, target)
    },
  })

  const dropRing = (target: string) => (dropOn === target ? "bg-muted ring-1 ring-primary" : "")

  const renderEntry = (entry: ApikerScratchEntry, left: number) => (
    <div key={entry.id} className="flex flex-col gap-1">
      <div className="group/request flex items-center gap-0.5">
        <Button
          variant="ghost"
          size="xs"
          draggable
          onDragStart={(e: DragEvent) => {
            e.dataTransfer.setData(DRAG_TYPE, entry.id)
            e.dataTransfer.effectAllowed = "move"
          }}
          onDragEnd={() => setDropOn(null)}
          className="min-w-0 flex-1 shrink cursor-grab justify-start pr-2 font-normal text-muted-foreground active:cursor-grabbing"
          style={{ paddingLeft: left }}
          title={entry.name}
          onClick={() => onOpen(entry)}
        >
          <MethodBadge method={entry.steps[0]?.method} />
          <span className="truncate">{entry.name}</span>
          {runningIds.has(entry.id) && (
            <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
          )}
        </Button>
        <PresetSaveControl
          onSave={(name) => onSavePreset(entry.id, name)}
          onDelete={() => onDeleteEntry(entry)}
        />
      </div>
      <PresetList
        presets={presetsByRequest[entry.id] ?? []}
        indent={left + INDENT}
        runningIds={runningIds}
        onOpen={onOpenPreset}
        onDelete={onDeletePreset}
        onRename={onRenamePreset}
        onDuplicate={onDuplicatePreset}
      />
    </div>
  )

  const renderFolder = (folder: ScratchFolder, left: number) => {
    const isOpen = open.has(folder.path)
    const Chevron = isOpen ? ChevronDown : ChevronRight
    return (
      <div key={folder.path} className="flex flex-col gap-1">
        <div className={`group/folder flex items-center rounded-md ${dropRing(folder.path)}`} {...dropHandlers(folder.path)}>
          <Button
            variant="ghost"
            size="sm"
            className={`min-w-0 flex-1 cursor-pointer justify-start gap-1 pr-2 font-normal ${TREE_ROW}`}
            style={{ paddingLeft: left }}
            aria-expanded={isOpen}
            title={folder.path}
            onClick={() => toggleFolder(folder.path)}
          >
            <Chevron className="size-3 shrink-0" aria-hidden="true" />
            <Folder className="size-3 shrink-0" aria-hidden="true" />
            <span className="truncate">{folder.name}</span>
            <span className="ml-auto pl-2 tabular-nums text-muted-foreground">{folder.total}</span>
          </Button>
          <Button
            variant="ghost"
            size="icon-sm"
            className="shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/folder:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
            title={`New folder in ${folder.name}`}
            aria-label={`New folder in ${folder.name}`}
            onClick={() => setCreating(`${folder.path}/`)}
          >
            <FolderPlus className="size-3.5" aria-hidden="true" />
          </Button>
        </div>
        {isOpen && (
          <>
            {folder.folders.map((child) => renderFolder(child, left + INDENT))}
            {folder.entries.map((entry) => renderEntry(entry, left + INDENT + 4))}
          </>
        )}
      </div>
    )
  }

  const ChevronRoot = collapsed ? ChevronRight : ChevronDown
  return (
    <div className="flex flex-col gap-1">
      <div className={`flex items-center gap-0.5 rounded-md ${dropRing("")}`} {...dropHandlers("")}>
        <Button
          variant="outline"
          onClick={() => { onSelect(); toggleCollapsed() }}
          className="min-w-0 flex-1 shrink-0 cursor-pointer justify-start gap-1.5"
          aria-expanded={!collapsed}
        >
          <ChevronRoot className="size-3.5 shrink-0" aria-hidden="true" />
          <span className="truncate">Playground ({entries.length})</span>
        </Button>
        <Button
          variant="ghost"
          size="icon-sm"
          className="shrink-0 cursor-pointer text-muted-foreground"
          title="New folder"
          aria-label="New Playground folder"
          onClick={() => setCreating("")}
        >
          <FolderPlus className="size-3.5" aria-hidden="true" />
        </Button>
      </div>
      {creating !== null && (
        <Input
          autoFocus
          value={creating}
          placeholder="Folder name (a/b nests)"
          className="h-7 text-xs"
          onChange={(e) => setCreating(e.target.value)}
          onBlur={commitFolder}
          onKeyDown={(e) => {
            if (e.key === "Enter") commitFolder()
            if (e.key === "Escape") setCreating(null)
          }}
        />
      )}
      {!collapsed && (
        <>
          {tree.folders.map((folder) => renderFolder(folder, 8))}
          {tree.entries.map((entry) => renderEntry(entry, 20))}
        </>
      )}
    </div>
  )
}
