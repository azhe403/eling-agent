"use client"

import { useEffect, useState } from "react"
import {
  Check,
  Copy,
  ExternalLink,
  Loader2,
  PackageCheck,
  Pencil,
  RotateCcw,
  Trash2,
  X,
} from "lucide-react"

import { Button } from "@/components/ui/button"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Skeleton } from "@/components/ui/skeleton"
import { ApiError } from "@/lib/api"
import { utcToLocal } from "@/lib/date-utils"
import type { Skill, SkillFormData, SkillListItem } from "@/lib/types"
import { cn } from "@/lib/utils"
import { originBadgeClass } from "./SkillCard"

export type SkillDetailPanelProps = {
  /** "aside" docks right of the grid (wide screens); "stacked" renders under it. */
  variant?: "aside" | "stacked"
  /** Compact list-item shape; always present for a selected skill. */
  summary: SkillListItem | null
  /** Full detail once GET /api/skills/{id} lands. */
  detail: Skill | null
  detailLoading: boolean
  /** Non-null when the detail fetch failed (404 = trashed skill). */
  detailError: string | null
  /** Create mode: empty form, POSTs a new eling skill on save. */
  createMode: boolean
  /** Trash view: skills offer Restore instead of Edit/Delete. */
  trashMode: boolean
  onClose: () => void
  onSaveEdit: (id: string, data: SkillFormData) => Promise<void>
  onCreate: (data: SkillFormData) => Promise<void>
  onDelete: (id: string) => void
  onRestore: (id: string) => void
  onAdopt: (id: string) => void
  /** Copies a sourced external skill into the catalog, keeping it externally owned. */
  onCopy: (id: string) => void
  /** Renames the skill (folder, frontmatter and index name). */
  onRename: (id: string, newName: string) => Promise<void>
}

function parseTags(input: string): string[] {
  return input
    .split(",")
    .map((t) => t.trim().toLowerCase())
    .filter((t) => t.length > 0)
}

/**
 * What the rename dialog starts from: the base name without the source
 * namespace (`target-authoring-opencode` -> `target-authoring`), so a small
 * edit does not retype the whole name.
 */
export function renameSeedFor(name: string, upstream: string | undefined, isExternal: boolean): string {
  if (!isExternal || !upstream) return name
  const marker = `-${upstream}`
  const index = name.lastIndexOf(marker)
  if (index <= 0) return name
  const tail = name.slice(index + marker.length)
  return tail === "" || /^-\d+$/.test(tail) ? name.slice(0, index) : name
}

export function SkillDetailPanel({
  variant = "aside",
  summary,
  detail,
  detailLoading,
  detailError,
  createMode,
  trashMode,
  onClose,
  onSaveEdit,
  onCreate,
  onDelete,
  onRestore,
  onAdopt,
  onCopy,
  onRename,
}: SkillDetailPanelProps) {
  // The parent keys this panel on (createMode | skill id), so entering
  // create mode or switching skills remounts with fresh form state — no
  // reset effect required.
  const [mode, setMode] = useState<"view" | "edit">(createMode ? "edit" : "view")
  const [name, setName] = useState(createMode ? "" : (detail?.name ?? ""))
  const [description, setDescription] = useState(createMode ? "" : (detail?.description ?? ""))
  const [tagsInput, setTagsInput] = useState(createMode ? "" : (detail?.tags.join(", ") ?? ""))
  const [body, setBody] = useState(createMode ? "" : (detail?.body ?? ""))
  const [saving, setSaving] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)
  const [copiedField, setCopiedField] = useState<string | null>(null)
  // External skills are another tool's files: the first Edit click only asks.
  const [externalEditConfirm, setExternalEditConfirm] = useState(false)
  // Rename-only flow: a small dialog, not the full edit form.
  const [renameOpen, setRenameOpen] = useState(false)
  const [renameDraft, setRenameDraft] = useState("")
  const [renameError, setRenameError] = useState<string | null>(null)

  const skill: Skill | null = detail
  const isExternal = (skill?.origin ?? summary?.origin) === "external"
  const canEdit = !createMode && !trashMode && skill !== null
  // A sourced row is another tool's file: deleting it moves that folder into
  // the Eling trash (restorable), it is never purged from the dashboard.
  const hasSource = summary?.source != null
  const canDelete = !createMode && !trashMode && (skill !== null || summary !== null)
  // Adopt is the one-way ownership flip open to external skills: permanent,
  // in place, content preserved. Only offered for external skills in view mode.
  // Store rows are external, but they are owned by the store: Adopt is
  // refused by the backend, so it must not be offered here either.
  const isStoreRow = (skill?.tags ?? summary?.tags ?? []).includes("skill-store")
  const canAdopt = !createMode && !trashMode && isExternal && !isStoreRow && (skill !== null || summary !== null)
  // Copy is the non-owning variant of adopt, for sourced skills only: it
  // duplicates the skill into the catalog but keeps it externally owned.
  const canCopy = canAdopt && hasSource
  const canRestore = !createMode && trashMode

  // Escape closes the panel in view mode only — in (create|edit) forms the
  // user's typed work must not vanish on an accidental Escape.
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape" && mode !== "edit") onClose()
    }
    window.addEventListener("keydown", onKeyDown)
    return () => window.removeEventListener("keydown", onKeyDown)
  }, [onClose, mode])

  const copy = (text: string, field: string) => {
    navigator.clipboard?.writeText(text).catch(() => {
      // Clipboard can be blocked; the copy is a convenience, never an error.
    })
    setCopiedField(field)
    setTimeout(() => setCopiedField(null), 1500)
  }

  const enterEdit = () => {    setName(skill?.name ?? "")
    setDescription(skill?.description ?? "")
    setTagsInput(skill?.tags.join(", ") ?? "")
    setBody(skill?.body ?? "")
    setSaveError(null)
    setMode("edit")
  }

  const submitForm = async () => {
    const trimmedName = name.trim()
    const trimmedDescription = description.trim()
    if (!trimmedName || !trimmedDescription || !body.trim()) {
      setSaveError("Name, description and body are all required.")
      return
    }
    const payload: SkillFormData = {
      name: trimmedName,
      description: trimmedDescription,
      tags: parseTags(tagsInput),
      body,
    }
    setSaving(true)
    setSaveError(null)
    try {
      if (createMode) {
        await onCreate(payload)
      } else if (skill) {
        await onSaveEdit(skill.id, payload)
        setMode("view")
      }
    } catch (e) {
      setSaveError(
        e instanceof ApiError
          ? e.message
          : e instanceof Error
            ? e.message
            : "Save failed",
      )
    } finally {
      setSaving(false)
    }
  }

  const submitRename = async () => {
    const targetId = summary?.id ?? skill?.id
    const newName = renameDraft.trim()
    if (!targetId) {
      return
    }

    if (!newName) {
      setRenameError("A name is required.")
      return
    }

    setRenameError(null)
    try {
      await onRename(targetId, newName)
      setRenameOpen(false)
    } catch (e) {
      setRenameError(e instanceof Error ? e.message : "Rename failed")
    }
  }

  const displayName = skill?.name ?? summary?.name ?? ""
  const displayOrigin = skill?.origin ?? summary?.origin ?? "eling"
  const displayPath = skill?.path ?? summary?.path ?? ""
  const displayUpdated = skill?.updatedAt ?? summary?.updatedAt ?? ""
  const displayTags = skill?.tags ?? summary?.tags ?? []

  const relatedMemories = skill?.relatedMemories ?? []
  const relatedSnippets = skill?.relatedSnippets ?? []

  const isEditor = mode === "edit"

  const containerClasses =
    variant === "aside"
      ? cn(
          "sticky top-16 hidden flex-1 min-w-[380px] shrink-0 flex-col border-l bg-background xl:flex",
          // Editor = full-height editor surface; view mode hugs content.
          isEditor
            ? "h-[calc(100dvh-4rem)] overflow-hidden"
            : "max-h-[calc(100dvh-4rem)] overflow-y-auto self-start"
        )
      : "flex w-full min-w-0 flex-col rounded-xl border bg-background xl:hidden"

  return (
    <aside aria-label="Skill detail" className={cn("flex-col", containerClasses)}>
      <div className={cn("flex min-h-0 flex-col gap-3 p-4", isEditor && "h-full flex-1")}>
        {/* Header: name + origin badge + close */}
        <div className="flex items-start justify-between gap-2 border-b border-border/40 pb-3">
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-2">
              <h2 className="break-all text-base font-semibold leading-tight">
                {createMode ? "New Skill" : displayName}
              </h2>
              {!createMode && (
                <span
                  className={`rounded-md px-2 py-0.5 text-xs font-medium ${originBadgeClass(displayOrigin)}`}
                >
                  {displayOrigin}
                </span>
              )}
            </div>
            {!createMode && displayPath && (
              <div
                className="mt-1.5 truncate font-mono text-[11px] text-muted-foreground"
                title={displayPath}
              >
                {displayPath}
              </div>
            )}
          </div>
          <Button
            variant="ghost"
            size="icon"
            className="size-7 shrink-0 text-muted-foreground hover:text-foreground"
            onClick={onClose}
            aria-label="Close panel"
          >
            <X className="size-4" />
          </Button>
        </div>

        {/* Top action bar: delete/edit (view mode) or restore (trash mode). Hidden in edit/create mode — the form has its own Save/Cancel. */}
        {mode !== "edit" && (
          <div className="flex items-center justify-end gap-2 border-b border-border/40 pb-3">
            {canRestore ? (
            <>
              <span className="mr-auto text-[11px] text-muted-foreground">
                Trash view — restore moves the skill back to the catalog.
              </span>
              <Button
                variant="outline"
                size="sm"
                className="h-9 gap-2 px-3 text-xs"
                  onClick={() => summary && onRestore(summary.id)}
              >
                <RotateCcw className="size-4" />
                Restore
              </Button>
            </>
          ) : (
            <>
              {canCopy && (
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => summary && onCopy(summary.id)}
                  aria-label="Copy skill to catalog"
                  title="Copy into the Eling catalog as an external skill (the original stays)"
                  className="h-9 gap-2 px-3 text-xs"
                >
                  <Copy className="size-4" />
                  Copy
                </Button>
              )}
              {canAdopt && (
                <Button
                  variant="default"
                  size="sm"
                  onClick={() => summary && onAdopt(summary.id)}
                  aria-label="Adopt skill"
                  title="Adopt this skill into Eling management (permanent, in place)"
                  className="h-9 gap-2 px-3 text-xs font-semibold"
                >
                  <PackageCheck className="size-4" />
                  Adopt
                </Button>
              )}
              <Button
                variant="outline"
                size="sm"
                className="h-9 gap-2 px-3 text-xs text-muted-foreground hover:text-destructive"
                onClick={() => summary && onDelete(summary.id)}
                disabled={!canDelete}
                aria-label="Delete skill"
                title={
                  isExternal
                    ? "Move to trash (restorable — the folder is not edited)"
                    : trashMode
                      ? "Unavailable in trash view"
                      : "Move to trash"
                }
              >
                <Trash2 className="size-4" />
              Delete
              </Button>
              {/* A disabled button swallows pointer events, so the tooltip
                  lives on the wrapper where it still shows. */}
              <span
                className="inline-flex"
                title={
                  canEdit
                    ? isExternal
                      ? "Edit this external skill (writes to its own SKILL.md)"
                      : "Edit this skill"
                    : "Load the skill first"
                }
              >
                <Button
                  variant="outline"
                  size="sm"
                  className="h-9 gap-2 px-3 text-xs"
                  onClick={() => (isExternal ? setExternalEditConfirm(true) : enterEdit())}
                  disabled={!canEdit}
                >
                  <Pencil className="size-4" />
                  Edit
                </Button>
              </span>
              <Button
                variant="outline"
                size="sm"
                className="h-9 gap-2 px-3 text-xs"
                onClick={() => {
                  // A sourced index name is namespaced; seed with the base so
                  // a small edit does not retype it.
                  setRenameDraft(
                    renameSeedFor(displayName, summary?.source?.upstream, isExternal),
                  )
                  setRenameError(null)
                  setRenameOpen(true)
                }}
                aria-label="Rename skill"
              >
                Rename
              </Button>
            </>
          )}
          </div>
        )}

        {mode === "edit" ? (
          <div className="flex min-h-0 flex-1 flex-col gap-3">
            {saveError && (
              <div className="rounded-lg border border-destructive/50 bg-destructive/10 p-3 text-xs text-destructive">
                {saveError}
              </div>
            )}
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="skill-name">Name</Label>
              <Input
                id="skill-name"
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="kebab-case-name"
                className="font-mono text-sm"
                disabled={isExternal}
              />
              {!createMode && (
                <p className="text-[11px] text-muted-foreground">
                  {isExternal
                    ? "External skills cannot be renamed; only their content is editable."
                    : "Renaming moves the skill folder; the id stays stable."}
                </p>
              )}
            </div>
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="skill-description">Description</Label>
              <Input
                id="skill-description"
                value={description}
                onChange={(e) => setDescription(e.target.value)}
                placeholder="One line on when to use this skill"
              />
            </div>
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="skill-tags">Tags</Label>
              <Input
                id="skill-tags"
                value={tagsInput}
                onChange={(e) => setTagsInput(e.target.value)}
                placeholder="comma, separated, tags"
              />
            </div>
            <div className="flex min-h-0 flex-1 flex-col gap-1.5">
              <Label htmlFor="skill-body">SKILL.md body</Label>
              <textarea
                id="skill-body"
                value={body}
                onChange={(e) => setBody(e.target.value)}
                spellCheck={false}
                className="h-full min-h-48 w-full resize-none rounded-md border border-input bg-transparent px-3 py-2 font-mono text-xs leading-relaxed shadow-xs outline-none focus-visible:border-ring focus-visible:ring-2 focus-visible:ring-ring/40"
                placeholder={"# Skill\n\nWhat the agent should do…"}
              />
            </div>
            <div className="flex items-center justify-end gap-2 pt-1">
              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  if (createMode) {
                    onClose()
                    return
                  }
                  setMode("view")
                  setSaveError(null)
                }}
                disabled={saving}
              >
                Cancel
              </Button>
              <Button size="sm" onClick={() => void submitForm()} disabled={saving}>
                {saving && <Loader2 className="size-4 animate-spin" />}
                {createMode ? "Create Skill" : "Save"}
              </Button>
            </div>
          </div>
        ) : (
          <>
            {/* Meta rows: id + updated */}
            <dl className="grid grid-cols-1 gap-2 text-xs">
              <div className="flex items-center gap-2">
                <dt className="w-16 shrink-0 text-muted-foreground">id</dt>
                <dd className="min-w-0 flex-1 truncate font-mono text-[11px]" title={skill?.id ?? summary?.id ?? ""}>
                  {skill?.id ?? summary?.id ?? "—"}
                </dd>
                {(skill?.id ?? summary?.id) && (
                  <button
                    type="button"
                    onClick={() => copy(skill?.id ?? summary?.id ?? "", "id")}
                    className="shrink-0 text-muted-foreground transition-colors hover:text-foreground"
                    aria-label="Copy skill id"
                    title="Copy skill id"
                  >
                    {copiedField === "id" ? (
                      <Check className="size-3.5 text-green-500" />
                    ) : (
                      <Copy className="size-3.5" />
                    )}
                  </button>
                )}
              </div>
              <div className="flex items-center gap-2">
                <dt className="w-16 shrink-0 text-muted-foreground">updated</dt>
                <dd className="text-[11px]">{utcToLocal(displayUpdated) || "—"}</dd>
              </div>
            </dl>

            {/* Tag chips */}
            {displayTags.length > 0 && (
              <div className="flex flex-wrap items-center gap-1.5 text-xs">
                {displayTags.map((tag) => (
                  <span
                    key={tag}
                    className="rounded-md bg-secondary px-2 py-0.5 text-secondary-foreground"
                  >
                    #{tag}
                  </span>
                ))}
              </div>
            )}

            {isExternal && (
              <div className="flex items-start gap-2 rounded-lg border border-amber-500/30 bg-amber-500/5 px-3 py-2 text-[10px] leading-snug text-amber-700 dark:text-amber-400">
                <ExternalLink className="mt-0.5 size-3.5 shrink-0" />
                <span>
                  External (managed by other tooling) — editing writes directly
                  to its SKILL.md in the owner&apos;s folder; Delete moves it to trash
                  (restorable). Adopt takes ownership in place, permanently.
                </span>
              </div>
            )}

            {detailLoading && !skill ? (
              <div className="flex flex-col gap-2">
                <Skeleton className="h-4 w-3/4" />
                <Skeleton className="h-4 w-2/3" />
                <Skeleton className="h-40 w-full rounded-lg" />
              </div>
            ) : detailError && !skill ? (
              <div className="rounded-lg border border-dashed p-3 text-xs text-muted-foreground">
                {detailError}
              </div>
            ) : skill ? (
              <>
                {/* Related references */}
                {relatedMemories.length > 0 && (
                  <div className="flex flex-col gap-1.5">
                    <div className="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">
                      Related memories
                    </div>
                    <ul className="flex flex-col gap-1">
                      {relatedMemories.map((ref) => (
                        <li
                          key={`mem-${ref.id}`}
                          className="flex items-center justify-between gap-2 rounded-md bg-muted/40 px-2 py-1 text-[11px]"
                        >
                          <a
                            href={`/dashboard/memories?q=${encodeURIComponent(ref.id)}`}
                            className="min-w-0 truncate font-mono text-foreground underline-offset-2 hover:text-primary hover:underline"
                            title={`Open memories search for ${ref.id}`}
                          >
                            {ref.id}
                          </a>
                          <span className="shrink-0 text-muted-foreground">
                            {ref.scope ? `${ref.scope} · ` : ""}
                            {ref.relation}
                          </span>
                        </li>
                      ))}
                    </ul>
                  </div>
                )}
                {relatedSnippets.length > 0 && (
                  <div className="flex flex-col gap-1.5">
                    <div className="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">
                      Related snippets
                    </div>
                    <ul className="flex flex-col gap-1">
                      {relatedSnippets.map((ref) => (
                        <li
                          key={`snip-${ref.id}`}
                          className="flex items-center justify-between gap-2 rounded-md bg-muted/40 px-2 py-1 text-[11px]"
                        >
                          <span
                            className="min-w-0 truncate font-mono"
                            title={ref.id}
                          >
                            {ref.id}
                          </span>
                          <button
                            type="button"
                            onClick={() => copy(ref.id, `snippet-${ref.id}`)}
                            className="shrink-0 text-muted-foreground transition-colors hover:text-foreground"
                            aria-label={`Copy snippet id ${ref.id}`}
                            title="Copy snippet id"
                          >
                            {copiedField === `snippet-${ref.id}` ? (
                              <Check className="size-3.5 text-green-500" />
                            ) : (
                              <Copy className="size-3.5" />
                            )}
                          </button>
                          <span className="shrink-0 text-muted-foreground">
                            {ref.relation}
                          </span>
                        </li>
                      ))}
                    </ul>
                  </div>
                )}

                {/* Full body */}
                <div className="flex flex-col gap-1.5">
                  <div className="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">
                    Body
                  </div>
                  <div className="markdown whitespace-pre-wrap break-words text-sm leading-relaxed">
                    {skill.body}
                  </div>
                </div>
              </>
            ) : null}

          </>
        )}
      </div>
      <AlertDialog open={externalEditConfirm} onOpenChange={setExternalEditConfirm}>
        <AlertDialogContent className="w-[94vw] sm:max-w-lg">
          <AlertDialogHeader>
            <AlertDialogTitle>Edit {displayName}?</AlertDialogTitle>
            <AlertDialogDescription>
              This skill is owned by other tooling. Saving writes directly to its
              SKILL.md, so the other tool sees your edits - and may overwrite them
              on its next sync. The skill stays externally owned.
            </AlertDialogDescription>
          </AlertDialogHeader>
          {displayPath && (
            <div className="rounded-lg border bg-muted/40 p-3 text-xs">
              <span className="break-all font-mono">{displayPath}</span>
            </div>
          )}
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => {
                setExternalEditConfirm(false)
                enterEdit()
              }}
            >
              Edit anyway
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={renameOpen} onOpenChange={setRenameOpen}>
        <AlertDialogContent className="w-[94vw] sm:max-w-lg">
          <AlertDialogHeader>
            <AlertDialogTitle>Rename {displayName}?</AlertDialogTitle>
            <AlertDialogDescription>
              {isExternal
                ? "The skill's own folder is renamed and its frontmatter name rewritten; the index name follows."
                : "The skill folder moves and its frontmatter name is rewritten; the id stays stable."}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <Input
            aria-label="New skill name"
            value={renameDraft}
            onChange={(e) => setRenameDraft(e.target.value)}
            placeholder="kebab-case-name"
            className="font-mono text-sm"
          />
          {renameError && <p className="text-xs text-destructive">{renameError}</p>}
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction onClick={() => void submitRename()}>Rename</AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </aside>
  )
}
