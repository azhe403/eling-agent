"use client"

import type { ReactNode } from "react"
import { X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

/** One save button of an inline editor; the first is what Enter runs. */
export type InlineSaveAction = {
  label: ReactNode
  onClick: () => void
  variant?: "default" | "outline"
  disabled?: boolean
}

type Props = {
  value: string
  onChange: (value: string) => void
  onCancel: () => void
  ariaLabel: string
  actions: InlineSaveAction[]
  /** Whether Enter runs the first save action; defaults to always. */
  canSubmit?: boolean
  invalid?: boolean
  placeholder?: string
  /** Monospace input, for a URL or another machine-written value. */
  mono?: boolean
  className?: string
  cancelLabel: string
}

/**
 * The one inline editor behind both the source name and URL edits: a focused
 * input, its save buttons and a cancel button, with Escape to cancel and Enter
 * to save. The caller supplies the save actions, which are where the two edits
 * differ (a URL can also be saved and resolved).
 */
export function SourceInlineEditor({
  value,
  onChange,
  onCancel,
  ariaLabel,
  actions,
  canSubmit = true,
  invalid,
  placeholder,
  mono = false,
  className,
  cancelLabel,
}: Props) {
  return (
    <div className={className ?? "flex flex-wrap items-center gap-1.5"}>
      <Input
        autoFocus
        value={value}
        aria-invalid={invalid}
        aria-label={ariaLabel}
        placeholder={placeholder}
        className={mono ? "h-7 min-w-0 flex-1 font-mono text-xs" : "h-7 min-w-0 flex-1 text-sm"}
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Escape") onCancel()
          if (e.key === "Enter" && canSubmit) { e.preventDefault(); actions[0]?.onClick() }
        }}
      />
      {actions.map((action) => (
        <Button
          key={String(action.label)}
          type="button"
          variant={action.variant}
          size="sm"
          className="h-7 cursor-pointer"
          disabled={action.disabled}
          onClick={action.onClick}
        >
          {action.label}
        </Button>
      ))}
      <Button
        type="button"
        variant="ghost"
        size="icon-sm"
        className="size-6 cursor-pointer text-muted-foreground"
        title="Cancel"
        aria-label={cancelLabel}
        onClick={onCancel}
      >
        <X className="size-3" aria-hidden="true" />
      </Button>
    </div>
  )
}
