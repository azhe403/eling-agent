"use client"

import { AlertCircle, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

import type { ApikerSpecSource } from "./apiker-client"
import { effectiveSourceName } from "./source-name"
import { formatTime } from "./source-format"
import { SourceStatusBadge } from "./SourceStatusBadge"

type Props = {
  source: ApikerSpecSource
  /** Replaces this source's document from an uploaded file; null when the picker was dismissed. */
  onReimportFile: (file: File | null) => void
  /** Opens the delete confirmation for this source. */
  onDelete: () => void
}

/**
 * The selected source's URL or file, its last outcome, and the actions that
 * change it: reimport the file in place (same source, position and name) or
 * delete it. A source with neither a URL nor a file gets a picker right here.
 */
export function SourceDetail({ source, onReimportFile, onDelete }: Props) {
  const hasLocation = Boolean(source.url || source.originalFileName)

  return (
    <div className="flex flex-col gap-3 rounded-md border p-3">
      <div className="flex flex-col gap-1">
        <div className="flex flex-wrap items-center gap-2">
          <p className="text-sm font-medium">Source detail</p>
          <SourceStatusBadge spec={source} />
        </div>
        <p className="text-xs text-muted-foreground">
          {source.kind === "url" ? "URL source" : "File source"} · {effectiveSourceName(source)} · last run {formatTime(source.lastRunAt)}
        </p>
        <p className="font-mono text-xs wrap-anywhere">
          {source.kind === "url" ? source.url : source.originalFileName ?? ""}
        </p>
        {source.lastError && (
          <p role="alert" className="text-xs text-destructive wrap-anywhere">{source.lastError}</p>
        )}
      </div>

      {!hasLocation ? (
        <div role="status" className="flex flex-wrap items-center gap-2 rounded-md border border-dashed p-2 text-xs text-muted-foreground">
          <AlertCircle className="size-4 shrink-0" aria-hidden="true" />
          <span className="min-w-0 flex-1">This source has neither a URL nor a file, so nothing can be fetched.</span>
          <Input
            type="file"
            accept=".json,application/json"
            className="h-7 max-w-64 text-xs"
            aria-label={`Choose a file for ${effectiveSourceName(source)}`}
            onChange={(e) => onReimportFile(e.target.files?.[0] ?? null)}
          />
        </div>
      ) : source.kind !== "url" ? (
        <div className="flex flex-wrap items-center gap-2">
          <span className="min-w-0 flex-1 text-xs text-muted-foreground">
            Reimport replaces this source&apos;s document; its position and name stay.
          </span>
          <Input
            type="file"
            accept=".json,application/json"
            className="h-7 max-w-64 text-xs"
            aria-label={`Reimport ${effectiveSourceName(source)}`}
            onChange={(e) => onReimportFile(e.target.files?.[0] ?? null)}
          />
        </div>
      ) : null}

      <div className="flex justify-end">
        <Button
          type="button"
          variant="ghost"
          size="sm"
          className="cursor-pointer text-destructive hover:text-destructive"
          onClick={onDelete}
        >
          <Trash2 aria-hidden="true" /> Delete source
        </Button>
      </div>
    </div>
  )
}
