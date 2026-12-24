"use client"

import { Check, Copy, Pencil, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { utcToLocal } from "@/lib/date-utils"
import { statusBadge, typeBadge } from "@/lib/types"
import type { Memory } from "@/lib/types"

export type MemoryCardProps = {
  memory: Memory
  copiedId: string | null
  onCopy: (text: string, id: string) => void
  onEdit: (id: string) => void
  onDelete: (m: Memory) => void
  onPromote: (m: Memory) => void
  onCopyToProject: (m: Memory, projectRoot: string) => void
  onMoveTier: (m: Memory, target: "project" | "project-local") => void
  onMoveWorkspace: (m: Memory) => void
}

export function MemoryCard({
  memory: m,
  copiedId,
  onCopy,
  onEdit,
  onDelete,
  onPromote,
  onCopyToProject,
  onMoveTier,
  onMoveWorkspace,
}: MemoryCardProps) {
  return (
    <div className="group flex flex-col gap-2.5 rounded-xl border bg-card p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5 text-xs">
          <span
            className={`rounded-md px-2 py-0.5 font-medium ${typeBadge[m.type] ?? typeBadge.Note}`}
          >
            {m.type}
          </span>
          {m.status !== "Active" && (
            <span
              className={`rounded-md px-2 py-0.5 font-medium ${statusBadge[m.status] ?? statusBadge.Archived}`}
            >
              {m.status}
            </span>
          )}
          {m.scope === "global" ? (
            <span className="rounded-md bg-blue-500/10 px-2 py-0.5 font-medium text-blue-600">
              🌐 Global
            </span>
          ) : (
            <>
              {m.project?.root ? (
                <button
                  type="button"
                  className="cursor-pointer rounded-md bg-amber-500/10 px-2 py-0.5 font-medium text-amber-600 transition-colors hover:bg-amber-500/20"
                  onClick={() => onMoveWorkspace(m)}
                  aria-label={`Move from ${m.project.id} to another workspace`}
                  title="Move to another workspace"
                >
                  📁 {m.project.id}
                </button>
              ) : (
                <span className="rounded-md bg-amber-500/10 px-2 py-0.5 font-medium text-amber-600">
                  📁 {m.project ? m.project.id : "Project"}
                </span>
              )}
              {m.scope === "project-local" && (
                <span className="rounded-md bg-violet-500/10 px-2 py-0.5 font-medium text-violet-600">
                  💻 Local
                </span>
              )}
            </>
          )}
        </div>

        <div className="flex items-center gap-1">
          {m.scope === "project" && (
            <Button
              variant="ghost"
              size="sm"
              className="text-muted-foreground hover:text-foreground text-xs h-7 px-2"
              onClick={() => onPromote(m)}
              aria-label="Promote to global"
              title="Promote to Global (copy, original stays)"
            >
              ↑ Global
            </Button>
          )}
          {m.scope === "project" && m.project?.root && (
            <Button
              variant="ghost"
              size="sm"
              className="text-muted-foreground hover:text-foreground text-xs h-7 px-2"
              onClick={() => onMoveTier(m, "project-local")}
              aria-label="Move to local-only"
              title="Move to Local (machine-only, leaves shared)"
            >
              💻 Local
            </Button>
          )}
          {m.scope === "project-local" && m.project?.root && (
            <Button
              variant="ghost"
              size="sm"
              className="text-muted-foreground hover:text-foreground text-xs h-7 px-2"
              onClick={() => onMoveTier(m, "project")}
              aria-label="Move to shared"
              title="Move to Shared (committed with the repo)"
            >
              📁 Shared
            </Button>
          )}
          {(m.scope === "global" || (m.scope === "project" && m.project?.root)) && (
            <Button
              variant="ghost"
              size="sm"
              className="text-muted-foreground hover:text-foreground text-xs h-7 px-2"
              onClick={() => onCopyToProject(m, "")}
              aria-label="Copy to project"
              title="Copy to Project"
            >
              ↓ Project
            </Button>
          )}
          <Button
            variant="ghost"
            size="icon"
            className="text-muted-foreground hover:text-foreground size-7"
            onClick={() => onEdit(m.id)}
            aria-label="Edit memory"
          >
            <Pencil className="size-3.5" />
          </Button>
          <Button
            variant="ghost"
            size="icon"
            className="text-muted-foreground hover:text-destructive size-7"
            onClick={() => onDelete(m)}
            aria-label="Delete memory"
          >
            <Trash2 className="size-3.5" />
          </Button>
        </div>
      </div>

      <p className="w-full whitespace-pre-wrap break-words text-sm leading-relaxed">
        {m.content}
      </p>

      <div className="flex flex-wrap items-center gap-1.5 text-xs">
        {m.tags?.map((tag) => (
          <span
            key={tag}
            className="rounded-md bg-secondary px-2 py-0.5 text-secondary-foreground"
          >
            #{tag}
          </span>
        ))}
      </div>

      <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1 text-[11px] text-muted-foreground pt-1">
        <button
          onClick={() => onCopy(m.id, m.id)}
          className="inline-flex items-center gap-1 font-mono text-[11px] hover:text-foreground transition-colors cursor-pointer bg-muted/50 hover:bg-muted rounded px-1.5 py-0.5"
          title={`Copy full ID: ${m.id}`}
        >
          <span className="break-all">ID: {m.id}</span>
          {copiedId === m.id ? (
            <Check className="size-3 text-green-500" />
          ) : (
            <Copy className="size-3 opacity-60 hover:opacity-100" />
          )}
        </button>

        <span>•</span>
        <span>Created: {utcToLocal(m.createdAt)}</span>
        <span>•</span>
        <span>Updated: {utcToLocal(m.updatedAt || m.createdAt)}</span>
      </div>
    </div>
  )
}