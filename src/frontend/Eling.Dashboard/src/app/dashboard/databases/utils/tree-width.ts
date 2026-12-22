/**
 * The width of the Connections column: a drag preference remembered per
 * browser. It is clamped so the tree can neither vanish nor eat the content
 * column. Without a preference the width follows the screen, so only a dragged
 * width is ever stored.
 */

export const TREE_MIN_WIDTH = 200
export const TREE_MAX_WIDTH = 560
export const TREE_DEFAULT_WIDTH = 288
/** The default from WORKSPACE_PANEL_BREAKPOINT up, where long connection names fit. */
export const TREE_WIDE_DEFAULT_WIDTH = 384

export const clampTreeWidth = (width: number): number =>
  !Number.isFinite(width)
    ? TREE_DEFAULT_WIDTH
    : Math.min(TREE_MAX_WIDTH, Math.max(TREE_MIN_WIDTH, Math.round(width)))

/**
 * A stored width, or null when nothing valid was remembered. The plain default
 * counts as nothing: it used to be stored without anyone dragging the panel.
 */
export const parseTreeWidth = (raw: unknown): number | null =>
  typeof raw === "number" && raw !== TREE_DEFAULT_WIDTH ? clampTreeWidth(raw) : null

/** The width to show: the dragged one, else the default for this screen. */
export const resolveTreeWidth = (dragged: number | null, isWideScreen: boolean): number =>
  dragged ?? (isWideScreen ? TREE_WIDE_DEFAULT_WIDTH : TREE_DEFAULT_WIDTH)
