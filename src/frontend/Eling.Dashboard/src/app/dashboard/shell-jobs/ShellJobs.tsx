"use client"

import { useCallback, useMemo, useState } from "react"
import { useRouter, useSearchParams } from "next/navigation"
import { SquareTerminal } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"
import { selectAll, selectOnly, toggleRoots, type WorkspaceSelection } from "@/components/workspaces/selection"
import { useWorkspaceRows } from "@/components/workspaces/use-workspace-rows"
import { WorkspaceScopePanel } from "@/components/workspaces/workspace-scope-panel"
import { WorkspaceSelect } from "@/components/workspaces/workspace-select"
import { useMediaQuery } from "@/hooks/use-media-query"
import { WORKSPACE_PANEL_BREAKPOINT } from "@/lib/constants"
import { loadPageParam, savePageParam } from "@/lib/persisted-state"

import { ShellJobsCard } from "./ShellJobsCard"
import { WORKSPACE_PARAM, applySelection, selectionFromParams } from "./shell-jobs-scope"

const PAGE = "shell-jobs"

export function ShellJobs() {
  const searchParams = useSearchParams()
  const router = useRouter()
  const { rows } = useWorkspaceRows()
  const allRoots = useMemo(() => rows.map((row) => row.root), [rows])
  // The full workspace tree is a very-wide-screen surface; below it the same
  // scope is reachable through the compact picker (same rule as Docs).
  const workspaceSidebar = useMediaQuery(`(min-width: ${WORKSPACE_PANEL_BREAKPOINT}px)`)

  // URL, then the saved scope on a bare address, then every workspace.
  const [selection, setSelection] = useState<WorkspaceSelection>(() => {
    const fromUrl = selectionFromParams(searchParams)
    if (fromUrl.kind === "workspaces" || searchParams.toString() !== "") return fromUrl
    const roots = (loadPageParam(PAGE, WORKSPACE_PARAM) ?? "").split(",").map((root) => root.trim()).filter(Boolean)
    return roots.length > 0 ? { kind: "workspaces", roots } : fromUrl
  })

  const apply = useCallback(
    (next: WorkspaceSelection) => {
      setSelection(next)
      savePageParam(PAGE, WORKSPACE_PARAM, next.kind === "workspaces" ? next.roots.join(",") : null)
      const qs = applySelection(new URLSearchParams(searchParams.toString()), next).toString()
      router.replace(qs ? `/dashboard/shell-jobs?${qs}` : "/dashboard/shell-jobs", { scroll: false })
    },
    [router, searchParams],
  )

  const handlers = {
    rows,
    selection,
    onSelectAll: () => apply(selectAll()),
    onSelectOnly: (root: string) => apply(selectOnly(root)),
    onToggleRoots: (roots: readonly string[]) => apply(toggleRoots(selection, roots, allRoots)),
  }

  return (
    <div className="flex h-dvh w-full flex-col overflow-hidden">
      <DashboardHeader label="Shell Jobs" />

      <div className="flex min-h-0 w-full flex-1">
        {workspaceSidebar ? <WorkspaceScopePanel {...handlers} /> : null}

        <div className="flex min-h-0 min-w-0 flex-1 flex-col gap-4 p-4">
          <div className={workspaceSidebar ? "hidden" : ""}>
            <WorkspaceSelect {...handlers} forceVisible />
          </div>
          <ShellJobsCard workspaceSelection={selection} />
          <p className="flex items-center gap-2 text-xs leading-relaxed text-muted-foreground">
            <SquareTerminal className="size-4 shrink-0" />
            Start a long-running job from chat with <code>shell_job_start</code>; list and stop them there with{" "}
            <code>shell_job_list</code> and <code>shell_job_stop</code>.
          </p>
        </div>
      </div>
    </div>
  )
}
