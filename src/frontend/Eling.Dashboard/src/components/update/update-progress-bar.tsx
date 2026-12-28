"use client"

/** Determinate install progress shared by the banner and the Settings Updates panel. */
export function UpdateProgressBar({ percent, label }: { percent: number; label: string }) {
  return (
    <div
      className="h-1.5 flex-1 overflow-hidden rounded-full bg-muted"
      role="progressbar"
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={percent}
      aria-label={label}
    >
      <div className="h-full rounded-full bg-amber-500 transition-all" style={{ width: `${percent}%` }} />
    </div>
  )
}
