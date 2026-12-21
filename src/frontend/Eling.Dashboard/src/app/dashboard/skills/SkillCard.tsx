"use client"

import { Copy, Download, PackageCheck, Trash2 } from "lucide-react"

import { utcToLocal } from "@/lib/date-utils"
import type { SkillListItem } from "@/lib/types"
import { cn } from "@/lib/utils"

export type SkillCardProps = {
  skill: SkillListItem
  selected: boolean
  trashMode: boolean
  onSelect: (skill: SkillListItem) => void
  onDelete?: (skill: SkillListItem) => void
  /** Quick action shown for external skills only; opens the adopt confirm dialog. */
  onAdopt?: (skill: SkillListItem) => void
  /** Quick action for store-sourced skills: install a copy into the catalog. */
  onInstall?: (skill: SkillListItem) => void
  /**
   * Quick action for skills sourced from another tool: copy into the catalog
   * while keeping it externally owned (the original stays untouched).
   */
  onCopy?: (skill: SkillListItem) => void
  /**
   * Origin and source badges. Off in views where they carry no information
   * (the Store view: every row is external and from the store).
   */
  showProvenance?: boolean
  /** The store repository the skill comes from, for the Store view. */
  showRepository?: boolean
  /** Tag chips; off where tags are bookkeeping (installed/store markers). */
  showTags?: boolean
}

export function originBadgeClass(origin: string): string {
  return origin === "external"
    ? "bg-amber-500/10 text-amber-600 dark:text-amber-400"
    : "bg-blue-500/10 text-blue-600 dark:text-blue-400"
}

/**
 * The store repository key of a skill: a store row carries it in its upstream
 * (`store:<key>`), an installed copy only in its `store-<key>` tag.
 */
export function storeRepositoryOf(skill: SkillListItem): string | null {
  const upstream = skill.source?.upstream
  if (upstream?.startsWith("store:")) {
    return upstream.slice("store:".length)
  }

  const tag = skill.tags?.find((t) => t.startsWith("store-"))
  return tag ? tag.slice("store-".length) : null
}

export function SkillCard({
  skill,
  selected,
  trashMode,
  onSelect,
  onDelete,
  onAdopt,
  onInstall,
  onCopy,
  showProvenance = true,
  showRepository = false,
  showTags = true,
}: SkillCardProps) {
  const repository = showRepository ? storeRepositoryOf(skill) : null
  return (
    <button
      type="button"
      onClick={() => onSelect(skill)}
      aria-pressed={selected}
      aria-label={`View skill ${skill.name}`}
      className={cn(
        "group flex h-full flex-col gap-2 rounded-xl border bg-card p-4 text-left transition-colors",
        "hover:border-foreground/25 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
        selected && "border-foreground/30 ring-1 ring-foreground/30",
      )}
    >
      {/* Top row: origin badge + actions */}
      <div className="flex items-start justify-between gap-2">
        <div className="flex flex-wrap items-center gap-1.5 text-xs">
          {showProvenance && (
            <>
              <span
                className={`rounded-md px-2 py-0.5 font-medium ${originBadgeClass(skill.origin)}`}
              >
                {skill.origin}
              </span>
              {skill.source && (
                <span
                  className="rounded-md bg-emerald-500/10 px-2 py-0.5 font-medium text-emerald-600 dark:text-emerald-400"
                  title={`Sourced from ${skill.source.upstream}`}
                >
                  {skill.source.upstream}
                </span>
              )}
            </>
          )}
          {repository && (
            <span
              className="max-w-full truncate rounded-md bg-emerald-500/10 px-2 py-0.5 font-medium text-emerald-600 dark:text-emerald-400"
              title={`Skill store repository: ${repository}`}
            >
              {repository}
            </span>
          )}
          {trashMode && (
            <span
              className="inline-flex items-center gap-1 rounded-md bg-muted px-2 py-0.5 font-medium text-muted-foreground"
              title="Trash view — the list includes trashed skills"
            >
              <Trash2 className="size-3" />
              trash view
            </span>
          )}
        </div>
        <div className="flex shrink-0 items-center gap-1.5">
          {!trashMode && onInstall && skill.source?.upstream?.startsWith("store:") && (
            <span
              role="button"
              tabIndex={0}
              aria-label={`Install ${skill.name}`}
              title="Install into the catalog (stays externally owned)"
              onClick={(e) => {
                e.stopPropagation()
                onInstall(skill)
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") {
                  e.preventDefault()
                  e.stopPropagation()
                  onInstall(skill)
                }
              }}
              className="rounded-md bg-emerald-500/10 p-2 text-emerald-600 transition-colors hover:bg-emerald-500/20 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring dark:text-emerald-400"
            >
              <Download className="size-5" />
            </span>
          )}
          {!trashMode && onCopy && skill.origin === "external" && skill.source &&
            !skill.source.upstream.startsWith("store:") && (
            <span
              role="button"
              tabIndex={0}
              aria-label={`Copy ${skill.name}`}
              title="Copy into the Eling catalog (stays externally owned; the original is untouched)"
              onClick={(e) => {
                e.stopPropagation()
                onCopy(skill)
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") {
                  e.preventDefault()
                  e.stopPropagation()
                  onCopy(skill)
                }
              }}
              className="rounded-md bg-secondary p-2 text-secondary-foreground transition-colors hover:bg-secondary/80 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <Copy className="size-5" />
            </span>
          )}
          {!trashMode && onAdopt && skill.origin === "external" && !skill.source?.upstream?.startsWith("store:") && (
            <span
              role="button"
              tabIndex={0}
              aria-label={`Adopt ${skill.name}`}
              title="Adopt — take ownership in place (permanent)"
              onClick={(e) => {
                e.stopPropagation()
                onAdopt(skill)
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") {
                  e.preventDefault()
                  e.stopPropagation()
                  onAdopt(skill)
                }
              }}
              className="rounded-md bg-primary/10 p-2 text-primary transition-colors hover:bg-primary/20 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <PackageCheck className="size-5" />
            </span>
          )}
          {/* A store row is a read-only snapshot of a repository: only an installed copy can be removed. */}
          {!trashMode && onDelete && !skill.source?.upstream?.startsWith("store:") && (
            <span
              role="button"
              tabIndex={0}
              aria-label={`Delete ${skill.name}`}
              title={
                skill.origin === "external"
                  ? "Move to trash (restorable — the folder is not edited)"
                  : "Move to trash"
              }
              onClick={(e) => {
                e.stopPropagation()
                onDelete(skill)
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter" || e.key === " ") {
                  e.preventDefault()
                  e.stopPropagation()
                  onDelete(skill)
                }
              }}
              className="rounded-md border border-destructive/20 bg-destructive/10 p-2 text-destructive transition-colors hover:bg-destructive/20 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <Trash2 className="size-5" />
            </span>
          )}
        </div>
      </div>

      {/* Name + description */}
      <div className="text-sm font-semibold leading-snug">{skill.name}</div>
      <p className="w-full text-sm leading-relaxed text-muted-foreground line-clamp-2">
        {skill.description}
      </p>

      {/* Footer: tags left, updated right, pinned to the bottom of the card */}
      <div className="mt-auto flex flex-wrap items-center justify-between gap-2 border-t border-border/40 pt-2 text-[10px] text-muted-foreground">
        <div className="flex flex-wrap items-center gap-1.5 text-xs">
          {showTags &&
            skill.tags.map((tag) => (
              <span
                key={tag}
                className="rounded-md bg-secondary px-2 py-0.5 text-secondary-foreground"
              >
                #{tag}
              </span>
            ))}
        </div>
        <span className="shrink-0">Updated: {utcToLocal(skill.updatedAt)}</span>
      </div>
    </button>
  )
}
