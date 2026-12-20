import * as React from "react"

import { cn } from "@/lib/utils"

/** Default segment text: the option with its first letter capitalized. */
const defaultLabel = <T extends string>(option: T): string =>
  option.charAt(0).toUpperCase() + option.slice(1)

export type SegmentedControlProps<T extends string> = {
  /** Accessible name of the group, e.g. "Sort workspaces". */
  label: string
  /** The selectable values, in display order. */
  options: readonly T[]
  /** The currently selected value. */
  value: T
  /** Called with the option the reader picks. */
  onChange: (next: T) => void
  /** Visible text per option; defaults to the option itself, first letter capitalized. */
  getLabel?: (option: T) => string
  /** Tooltip per option; undefined means no title. */
  getTitle?: (option: T) => string | undefined
  /** Extra content after the segments (e.g. a direction toggle). */
  trailing?: React.ReactNode
  /** Extra container classes, e.g. flex-wrap for a narrow toolbar. */
  className?: string
}

/**
 * A single-choice segmented control: one pill container of flat option
 * buttons, exactly one of them pressed.
 *
 * It owns the look (container, active/inactive segment) and the accessibility
 * contract (role="group" named by `label`, aria-pressed per segment). Callers
 * own the values, their labels, and whatever sits after the segments - so a
 * sort control, a status filter and a format picker all share this one module.
 */
export function SegmentedControl<T extends string>({
  label,
  options,
  value,
  onChange,
  getLabel,
  getTitle,
  trailing,
  className,
}: SegmentedControlProps<T>) {
  return (
    <div
      role="group"
      aria-label={label}
      data-slot="segmented-control"
      className={cn(
        "flex shrink-0 items-center gap-1 rounded-lg border bg-muted/40 p-1",
        className
      )}
    >
      {options.map((option) => (
        <button
          key={option}
          type="button"
          onClick={() => onChange(option)}
          aria-pressed={value === option}
          title={getTitle?.(option)}
          className={cn(
            "rounded-md px-2.5 py-1 text-xs font-medium whitespace-nowrap",
            value === option
              ? "bg-background text-foreground shadow-sm"
              : "text-muted-foreground hover:text-foreground"
          )}
        >
          {(getLabel ?? defaultLabel)(option)}
        </button>
      ))}
      {trailing}
    </div>
  )
}
