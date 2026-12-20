import { SegmentedControl } from "@/components/ui/segmented-control"

export type SortControlProps<T extends string> = {
  /** Accessible name of the group, e.g. "Sort workspaces". */
  label: string
  /** The selectable sort keys, in display order. */
  options: readonly T[]
  /** The currently selected key. */
  value: T
  /** Called with the key the reader picks. */
  onChange: (next: T) => void
  /** Visible text per key; defaults to the key itself, first letter capitalized. */
  getLabel?: (option: T) => string
  /** Tooltip per key; undefined means no title. */
  getTitle?: (option: T) => string | undefined
  /** Whether the order is currently reversed from its natural direction. */
  reversed: boolean
  /** Flip the direction of the chosen key. */
  onToggleDirection: () => void
  /** Accessible name and tooltip of the direction button, describing the next action. */
  directionLabel: string
  /** Extra container classes, e.g. flex-wrap for a narrow toolbar. */
  className?: string
}

/**
 * A sort control: a segmented key picker plus a direction toggle.
 *
 * The key segments are a SegmentedControl - the same pill shape the filters
 * use - so sort and filter toolbars across the app share one look. The
 * direction button is owned here because it is meaningless without a chosen
 * key: it mirrors the whole order rather than renaming any label.
 */
export function SortControl<T extends string>({
  label,
  options,
  value,
  onChange,
  getLabel,
  getTitle,
  reversed,
  onToggleDirection,
  directionLabel,
  className,
}: SortControlProps<T>) {
  /**
   * Clicking the already-chosen key flips the direction. The segment is
   * where the reader's attention already is, so it doubles as the mirror
   * toggle instead of doing nothing.
   */
  const handleChange = (next: T) => {
    if (next === value) onToggleDirection()
    else onChange(next)
  }

  return (
    <SegmentedControl
      label={label}
      options={options}
      value={value}
      onChange={handleChange}
      getLabel={getLabel}
      getTitle={getTitle}
      className={className}
      trailing={
        <button
          type="button"
          onClick={onToggleDirection}
          aria-pressed={reversed}
          aria-label={directionLabel}
          title={directionLabel}
          className="ml-1 inline-flex size-7 shrink-0 items-center justify-center rounded-md border border-border/50 bg-background text-xs font-medium text-foreground shadow-sm hover:bg-muted"
        >
          {reversed ? "↓" : "↑"}
        </button>
      }
    />
  )
}
