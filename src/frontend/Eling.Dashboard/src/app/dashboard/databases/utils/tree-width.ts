/**
 * The width of the Connections column: a drag preference remembered per
 * browser. It is clamped so the tree can neither vanish nor eat the content
 * column, and a stored value that is not a number falls back to the default.
 */

export const TREE_MIN_WIDTH = 200
export const TREE_MAX_WIDTH = 560
export const TREE_DEFAULT_WIDTH = 288

export const clampTreeWidth = (width: number): number =>
  !Number.isFinite(width)
    ? TREE_DEFAULT_WIDTH
    : Math.min(TREE_MAX_WIDTH, Math.max(TREE_MIN_WIDTH, Math.round(width)))

/** A stored width, or the default when nothing valid was remembered. */
export const parseTreeWidth = (raw: unknown): number =>
  typeof raw === "number" ? clampTreeWidth(raw) : TREE_DEFAULT_WIDTH
