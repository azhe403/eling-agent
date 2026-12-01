"use client"

import { ChevronDown, ChevronRight, Folder } from "lucide-react"

import type { ApikerRequest } from "./apiker-client"

type FolderNode = {
  name: string
  path: string
  folders: FolderNode[]
  requests: ApikerRequest[]
  total: number
}

const INDENT = 12

// Folders and requests keep the order the importer stored them in.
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
}

export function RequestTree({ moduleId, requests, indent, openFolders, onToggle, onOpen }: Props) {
  const render = (node: FolderNode, left: number) => (
    <>
      {node.folders.map((folder) => {
        const key = `${moduleId}:${folder.path}`
        const open = openFolders.has(key)
        const Chevron = open ? ChevronDown : ChevronRight
        return (
          <div key={key} className="flex flex-col gap-1">
            <button
              className="flex shrink-0 cursor-pointer items-center gap-1 rounded py-1 pr-2 text-left text-xs hover:bg-accent"
              style={{ paddingLeft: left }}
              aria-expanded={open}
              title={folder.name}
              onClick={() => onToggle(key)}
            >
              <Chevron className="size-3 shrink-0" aria-hidden="true" />
              <Folder className="size-3 shrink-0" aria-hidden="true" />
              <span className="truncate">{folder.name}</span>
              <span className="ml-auto pl-2 tabular-nums text-muted-foreground">{folder.total}</span>
            </button>
            {open && render(folder, left + INDENT)}
          </div>
        )
      })}
      {node.requests.map((request) => (
        <button
          key={request.id}
          className="shrink-0 cursor-pointer truncate rounded py-0.5 pr-2 text-left text-xs text-muted-foreground hover:bg-accent"
          style={{ paddingLeft: left + (node.path ? 4 : 0) }}
          title={request.name}
          onClick={() => onOpen(request)}
        >
          {request.name}
        </button>
      ))}
    </>
  )

  return render(buildFolders(requests), indent)
}
