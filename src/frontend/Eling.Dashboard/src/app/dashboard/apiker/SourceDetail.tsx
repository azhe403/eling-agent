"use client"

import type { ApikerSpecSource } from "./apiker-client"
import { effectiveSourceName } from "./source-name"
import { formatTime } from "./source-format"
import { SourceStatusBadge } from "./SourceStatusBadge"

/** The selected source's URL or file and its last outcome. */
export function SourceDetail({ source }: { source: ApikerSpecSource }) {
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
          {source.kind === "url" ? source.url : source.originalFileName ?? "openapi.json"}
        </p>
        {source.lastError && (
          <p role="alert" className="text-xs text-destructive wrap-anywhere">{source.lastError}</p>
        )}
      </div>
      {source.kind !== "url" && (
        <p className="text-xs text-muted-foreground">A file source has no URL; reimport the file to change it.</p>
      )}
    </div>
  )
}
