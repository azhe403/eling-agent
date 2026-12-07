import { selectAll, type WorkspaceSelection } from "@/components/workspaces/selection"

/**
 * Which workspaces the Shell Jobs list is narrowed to. The job registry is
 * global and a job does not record the workspace it belongs to, so a job
 * belongs to a workspace when its working directory is that workspace's root
 * or sits under it. This only narrows the view: it never changes what a job
 * may run, which the shell guard still decides on every start.
 */
export const WORKSPACE_PARAM = "workspace"

/** Repeated `workspace` params are an explicit root list; none means all. */
export function selectionFromParams(params: URLSearchParams): WorkspaceSelection {
  const roots = params.getAll(WORKSPACE_PARAM).map((root) => root.trim()).filter(Boolean)
  return roots.length > 0 ? { kind: "workspaces", roots } : selectAll()
}

/** The address with the selection written back; every other param is kept. */
export function applySelection(params: URLSearchParams, selection: WorkspaceSelection): URLSearchParams {
  const next = new URLSearchParams(params)
  next.delete(WORKSPACE_PARAM)
  if (selection.kind === "workspaces") {
    for (const root of selection.roots) next.append(WORKSPACE_PARAM, root)
  }
  return next
}

/** Windows paths are case-insensitive and either slash style, so both sides are read the same way. */
function normalize(path: string): string {
  return path.trim().replace(/\\/g, "/").replace(/\/+$/, "").toLowerCase()
}

/** True when `directory` is `root` itself or below it; `/srv/ab` is not inside `/srv/a`. */
function isInside(root: string, directory: string): boolean {
  const base = normalize(root)
  const target = normalize(directory)
  if (!base || !target) return false
  return target === base || target.startsWith(`${base}/`)
}

export function jobInWorkspace(
  job: { readonly workingDirectory: string },
  selection: WorkspaceSelection,
): boolean {
  if (selection.kind === "all") return true
  return selection.roots.some((root) => isInside(root, job.workingDirectory))
}
