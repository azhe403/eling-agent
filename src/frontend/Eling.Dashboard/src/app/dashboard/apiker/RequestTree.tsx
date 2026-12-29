"use client"

import { useState } from "react"
import { ChevronDown, ChevronRight, Folder, LoaderCircle, Plus, Terminal } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

import type { ApikerPreset, ApikerRequest } from "./apiker-client"
import { MethodBadge } from "./MethodLabel"
import { NameDialog } from "./NameDialog"
import { PresetList } from "./PresetList"
import { PresetSaveControl } from "./PresetSaveControl"

/** Keeps an open row unfilled, so only the selected module looks selected. */
export const TREE_ROW = "aria-expanded:bg-transparent aria-expanded:hover:bg-muted dark:aria-expanded:hover:bg-muted/50"

type FolderNode = {
  name: string
  path: string
  folders: FolderNode[]
  requests: ApikerRequest[]
  total: number
}

const INDENT = 12

// Folders and requests keep the order the server sends: folders A-Z, requests as stored.
function buildFolders(requests: ApikerRequest[]): FolderNode {
  const root: FolderNode = { name: "", path: "", folders: [], requests: [], total: 0 }
  for (const request of requests) {
    let node = root
    node.total += 1
    for (const part of request.folder?.split("/") ?? []) {
      let child = node.folders.find((f) => f.name === part)
      if (!child) {
        child = { name: part, path: node.path ? `${node.path}/${part}` : part, folders: [], requests: [], total: 0 }
        node.folders.push(child)
      }
      node = child
      node.total += 1
    }
    node.requests.push(request)
  }
  return root
}

type Props = {
  moduleId: string
  requests: ApikerRequest[]
  /** Left padding, in pixels, of the module's direct children. */
  indent: number
  openFolders: ReadonlySet<string>
  onToggle: (key: string) => void
  onOpen: (request: ApikerRequest) => void
  onDeleteRequest: (request: ApikerRequest) => void
  /** Saves a new request name; the server trims it and suffixes a taken one. */
  onRenameRequest: (request: ApikerRequest, name: string) => void
  presetsByRequest: Record<string, ApikerPreset[]>
  /** Tab ids with a run in flight; their rows show a spinner. */
  runningIds: ReadonlySet<string>
  onSavePreset: (requestId: string, name: string) => void
  onOpenPreset: (preset: ApikerPreset) => void
  onDeletePreset: (preset: ApikerPreset) => void
  onRenamePreset: (preset: ApikerPreset) => void
  /** Opens the duplicate dialog for a preset. */
  onDuplicatePreset: (preset: ApikerPreset) => void
  /** Adds a hand-written endpoint inside a folder (the folder's path). */
  onCreateEndpoint: (folder: string) => void
  /** Imports a curl command into a folder (the folder's path). */
  onImportCurl: (folder: string) => void
  /** True when the module or an ancestor owns at least one spec source; without one there is no tracking badge to show. */
  hasSpecSource: boolean
  /** True when the module resolves from a URL source: a manual request reads as detached. */
  urlSourceActive: boolean
}

export function RequestTree({ moduleId, requests, indent, openFolders, onToggle, onOpen, onDeleteRequest, onRenameRequest, presetsByRequest, runningIds, onSavePreset, onOpenPreset, onDeletePreset, onRenamePreset, onDuplicatePreset, onCreateEndpoint, onImportCurl, hasSpecSource, urlSourceActive }: Props) {
  // The request whose rename dialog is open, one at a time.
  const [renaming, setRenaming] = useState<ApikerRequest | null>(null)

  const render = (node: FolderNode, left: number) => (
    <>
      {node.folders.map((folder) => {
        const key = `${moduleId}:${folder.path}`
        const open = openFolders.has(key)
        const Chevron = open ? ChevronDown : ChevronRight
        return (
          <Collapsible key={key} open={open} onOpenChange={() => onToggle(key)} className="flex flex-col gap-1">
            <div className="group/folder flex items-center gap-0.5">
              <CollapsibleTrigger
                render={<Button variant="ghost" size="sm" />}
                className={`min-w-0 flex-1 shrink-0 cursor-pointer justify-start gap-1 pr-2 font-normal ${TREE_ROW}`}
                style={{ paddingLeft: left }}
                title={folder.name}
              >
                <Chevron className="size-3 shrink-0" aria-hidden="true" />
                <Folder className="size-3 shrink-0" aria-hidden="true" />
                <span className="truncate">{folder.name}</span>
                <span className="ml-auto pl-2 tabular-nums text-muted-foreground">{folder.total}</span>
              </CollapsibleTrigger>
              <DropdownMenu>
                <DropdownMenuTrigger
                  render={<Button variant="ghost" size="icon-sm" />}
                  className="size-5 shrink-0 cursor-pointer text-muted-foreground opacity-0 group-hover/folder:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
                  title={`New endpoint in ${folder.path}`}
                  aria-label={`New endpoint in ${folder.name}`}
                >
                  <Plus className="size-3" aria-hidden="true" />
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-40">
                  <DropdownMenuItem className="cursor-pointer" onClick={() => onCreateEndpoint(folder.path)}>
                    <Plus aria-hidden="true" /> New endpoint
                  </DropdownMenuItem>
                  <DropdownMenuItem className="cursor-pointer" onClick={() => onImportCurl(folder.path)}>
                    <Terminal aria-hidden="true" /> Import curl
                  </DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            </div>
            <CollapsibleContent className="flex flex-col gap-1">{render(folder, left + INDENT)}</CollapsibleContent>
          </Collapsible>
        )
      })}
      {node.requests.map((request) => {
        const childIndent = left + (node.path ? 4 : 0) + INDENT
        return (
          <div key={request.id} className="flex flex-col gap-1">
            <div className="group/request flex items-center gap-0.5">
              <Button
                variant="ghost"
                size="xs"
                className="min-w-0 flex-1 shrink cursor-pointer justify-start pr-2 font-normal text-muted-foreground"
                style={{ paddingLeft: left + (node.path ? 4 : 0) }}
                title={request.name}
                onClick={() => onOpen(request)}
              >
                <MethodBadge method={request.steps[0]?.method} />
                <span className="truncate">{request.name}</span>
                {request.source !== "openapi" && hasSpecSource && (
                  urlSourceActive ? (
                    <span
                      className="shrink-0 rounded border border-amber-500/50 bg-amber-500/10 px-1 text-[10px] leading-4 text-amber-700 dark:text-amber-400"
                      title="Added by hand - not tracked by the OpenAPI source. A reimport will not update it."
                    >
                      detached
                    </span>
                  ) : (
                    <span
                      className="shrink-0 rounded border px-1 text-[10px] leading-4 text-muted-foreground"
                      title="Not from the spec document"
                    >
                      manual
                    </span>
                  )
                )}
                {runningIds.has(request.id) && (
                  <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
                )}
              </Button>
              <PresetSaveControl
                onSave={(name) => onSavePreset(request.id, name)}
                onDelete={() => onDeleteRequest(request)}
                onRename={() => setRenaming(request)}
              />
            </div>
            <PresetList
              presets={presetsByRequest[request.id] ?? []}
              indent={childIndent}
              runningIds={runningIds}
              onOpen={onOpenPreset}
              onDelete={onDeletePreset}
              onRename={onRenamePreset}
              onDuplicate={onDuplicatePreset}
            />
          </div>
        )
      })}
    </>
  )

  return (
    <>
      {render(buildFolders(requests), indent)}
      {renaming && (
        <NameDialog
          inputId="apiker-request-name"
          title="Rename request"
          description="The request keeps its method, path and saved inputs; only its name changes."
          initialName={renaming.name}
          takenNames={requests
            .filter((request) => request.id !== renaming.id
              && request.steps[0]?.method === renaming.steps[0]?.method)
            .map((request) => request.name)}
          takenMessage="A request with that name and method already exists in this module"
          confirmLabel="Rename"
          onCancel={() => setRenaming(null)}
          onConfirm={(name) => {
            const target = renaming
            setRenaming(null)
            onRenameRequest(target, name)
          }}
        />
      )}
    </>
  )
}
