"use client"

import { ArrowDown, ArrowUp, Pencil, RefreshCw, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

import type { ApikerSpecSource } from "./apiker-client"
import type { InlineDraft } from "./source-inline-edit"
import { isHttpUrl } from "./source-detail"
import { formatTime } from "./source-format"
import { effectiveSourceName, generatedSourceName } from "./source-name"
import { SourceInlineEditor } from "./SourceInlineEditor"
import { SourceStatusBadge } from "./SourceStatusBadge"

type Props = {
  /** The module's sources, highest priority first. */
  specs: ApikerSpecSource[]
  /** True while any source action runs. */
  busy: boolean
  /** True while the chain is resolving, for the button's own state. */
  resolving: boolean
  onResolve: () => void
  urlDraft: InlineDraft | null
  nameDraft: InlineDraft | null
  onOpenUrl: (spec: ApikerSpecSource) => void
  onOpenName: (spec: ApikerSpecSource) => void
  onUrlChange: (value: string) => void
  onNameChange: (value: string) => void
  onCancelUrl: () => void
  onCancelName: () => void
  onSaveUrl: (resolveAfter: boolean) => void
  onSaveName: () => void
  onMove: (spec: ApikerSpecSource, by: -1 | 1) => void
  /** Replaces a source's document from a file; null when the picker was dismissed. */
  onReimportFile: (spec: ApikerSpecSource, file: File | null) => void
  onDelete: (spec: ApikerSpecSource) => void
}

/**
 * The source chain in priority order: resolve, inline name and URL edits,
 * reorder, reimport a file and delete. The first source that fetches and
 * parses wins; each row carries its own status and last run.
 */
export function SourceList({
  specs,
  busy,
  resolving,
  onResolve,
  urlDraft,
  nameDraft,
  onOpenUrl,
  onOpenName,
  onUrlChange,
  onNameChange,
  onCancelUrl,
  onCancelName,
  onSaveUrl,
  onSaveName,
  onMove,
  onReimportFile,
  onDelete,
}: Props) {
  const used = specs.find((s) => s.lastStatus === "ok") ?? null

  if (specs.length === 0) {
    return (
      <p className="text-sm text-muted-foreground">
        No spec source yet. Import one to get its endpoints; you can add more later and order them.
      </p>
    )
  }

  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-muted-foreground">
          Tried top-down: the first source that fetches and parses is used, the rest are skipped.
        </p>
        <Button
          className="cursor-pointer"
          disabled={busy}
          onClick={() => void onResolve()}
        >
          <RefreshCw className={resolving ? "motion-safe:animate-spin" : ""} aria-hidden="true" />
          {resolving ? "Resolving" : "Resolve chain"}
        </Button>
      </div>
      {used && (
        <p className="text-xs text-muted-foreground">
          In use now: {effectiveSourceName(used)}.
        </p>
      )}
      <ol className="flex flex-col gap-1.5">
        {specs.map((spec, index) => {
          const editing = urlDraft?.id === spec.id ? urlDraft : null
          const naming = nameDraft?.id === spec.id ? nameDraft : null
          return (
          <li
            key={spec.id}
            className="flex w-full flex-wrap items-center gap-2 rounded-md border px-2.5 py-2"
          >
            <span className="w-4 text-xs text-muted-foreground tabular-nums">{index + 1}</span>
            {naming !== null ? (
              <SourceInlineEditor
                className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5"
                value={naming.value}
                ariaLabel={`Name of ${effectiveSourceName(spec)}`}
                placeholder={generatedSourceName(spec)}
                onChange={onNameChange}
                onCancel={onCancelName}
                cancelLabel="Cancel name edit"
                actions={[{ label: "Save", onClick: onSaveName, disabled: busy }]}
              />
            ) : (
              <>
                <div
                  className="flex min-w-0 flex-1 items-center gap-2"
                  title={spec.kind === "url" ? spec.url ?? "" : `File ${spec.originalFileName ?? "openapi.json"}`}
                >
                  <span className="truncate text-sm">{effectiveSourceName(spec)}</span>
                  {/* Beside the name it edits, not in the right action cluster. */}
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    className="size-5 shrink-0 cursor-pointer text-muted-foreground"
                    disabled={busy}
                    title="Edit the name"
                    aria-label={`Edit the name of ${effectiveSourceName(spec)}`}
                    onClick={() => onOpenName(spec)}
                  >
                    <Pencil className="size-3" aria-hidden="true" />
                  </Button>
                  <span className="shrink-0 text-xs text-muted-foreground">
                    {spec.kind === "url" ? "URL" : "file"} · {spec.operationCount} ops
                    {spec.lastRunAt && ` · last run ${formatTime(spec.lastRunAt)}`}
                  </span>
                </div>
              </>
            )}
            <SourceStatusBadge spec={spec} />
            <Button
              variant="ghost"
              size="icon-sm"
              className="cursor-pointer"
              disabled={busy || index === 0}
              title="Move up"
              aria-label={`Move ${effectiveSourceName(spec)} up`}
              onClick={() => void onMove(spec, -1)}
            >
              <ArrowUp aria-hidden="true" />
            </Button>
            <Button
              variant="ghost"
              size="icon-sm"
              className="cursor-pointer"
              disabled={busy || index === specs.length - 1}
              title="Move down"
              aria-label={`Move ${effectiveSourceName(spec)} down`}
              onClick={() => void onMove(spec, 1)}
            >
              <ArrowDown aria-hidden="true" />
            </Button>
            <Button
              variant="ghost"
              size="icon-sm"
              className="cursor-pointer text-muted-foreground"
              disabled={busy}
              title="Delete source"
              aria-label={`Delete ${effectiveSourceName(spec)}`}
              onClick={() => onDelete(spec)}
            >
              <Trash2 aria-hidden="true" />
            </Button>
            {spec.kind === "url" ? (
              <div className="w-full pl-6">
                {editing !== null ? (
                  <SourceInlineEditor
                    mono
                    invalid={!isHttpUrl(editing.value)}
                    value={editing.value}
                    ariaLabel={`URL of ${effectiveSourceName(spec)}`}
                    onChange={onUrlChange}
                    onCancel={onCancelUrl}
                    cancelLabel="Cancel URL edit"
                    canSubmit={isHttpUrl(editing.value)}
                    actions={[
                      {
                        label: "Save",
                        variant: "outline",
                        onClick: () => onSaveUrl(false),
                        disabled: busy || !isHttpUrl(editing.value),
                      },
                      {
                        label: "Save & resolve",
                        onClick: () => onSaveUrl(true),
                        disabled: busy || !isHttpUrl(editing.value),
                      },
                    ]}
                  />
                ) : (
                  <button
                    type="button"
                    className="flex w-full min-w-0 cursor-pointer items-center gap-1 text-left font-mono text-xs text-muted-foreground hover:text-foreground"
                    title="Edit the URL"
                    onClick={() => onOpenUrl(spec)}
                  >
                    <span className="truncate">{spec.url}</span>
                    <Pencil className="size-3 shrink-0" aria-hidden="true" />
                  </button>
                )}
              </div>
            ) : (
              <div className="flex w-full flex-wrap items-center gap-2 pl-6">
                <span className="min-w-0 flex-1 text-xs text-muted-foreground">
                  {spec.originalFileName
                    ? "Reimport replaces this source's document; its position and name stay."
                    : "This source has neither a URL nor a file, so nothing can be fetched."}
                </span>
                <Input
                  type="file"
                  accept=".json,application/json"
                  className="h-7 max-w-64 text-xs"
                  aria-label={spec.originalFileName
                    ? `Reimport ${effectiveSourceName(spec)}`
                    : `Choose a file for ${effectiveSourceName(spec)}`}
                  onChange={(e) => onReimportFile(spec, e.target.files?.[0] ?? null)}
                />
              </div>
            )}
          </li>
          )
        })}
      </ol>
      {specs.some((s) => s.lastError) && (
        <p role="alert" className="text-sm text-destructive">
          Last error: {specs.find((s) => s.lastError)?.lastError}
        </p>
      )}
    </div>
  )
}
