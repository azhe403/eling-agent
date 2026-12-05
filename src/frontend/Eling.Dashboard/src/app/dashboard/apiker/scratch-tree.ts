import type { ApikerScratchEntry } from "./apiker-client"

export type ScratchFolder = {
  name: string
  path: string
  folders: ScratchFolder[]
  entries: ApikerScratchEntry[]
  /** Entries in this folder and every folder below it. */
  total: number
}

/**
 * Folders come from the server's list (so an empty one still shows) plus the
 * folder each entry sits in. Folders sort by name; entries keep stored order.
 */
export function buildScratchTree(entries: ApikerScratchEntry[], folders: string[]): ScratchFolder {
  const root: ScratchFolder = { name: "", path: "", folders: [], entries: [], total: 0 }
  const find = (path: string): ScratchFolder => {
    let node = root
    for (const part of path.split("/").filter(Boolean)) {
      let child = node.folders.find((f) => f.name === part)
      if (!child) {
        child = { name: part, path: node.path ? `${node.path}/${part}` : part, folders: [], entries: [], total: 0 }
        node.folders.push(child)
      }
      node = child
    }
    return node
  }

  for (const path of folders) find(path)
  for (const entry of entries) {
    const parts = entry.folder?.split("/").filter(Boolean) ?? []
    let node = root
    node.total += 1
    for (const part of parts) {
      node = find(node.path ? `${node.path}/${part}` : part)
      node.total += 1
    }
    node.entries.push(entry)
  }

  const sort = (node: ScratchFolder) => {
    node.folders.sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: "base" }))
    node.folders.forEach(sort)
  }
  sort(root)
  return root
}

/** The folder path to create: trimmed, blank parts dropped; null when nothing is left. */
export function cleanFolderPath(raw: string): string | null {
  const parts = raw.split("/").map((p) => p.trim()).filter(Boolean)
  return parts.length === 0 ? null : parts.join("/")
}
