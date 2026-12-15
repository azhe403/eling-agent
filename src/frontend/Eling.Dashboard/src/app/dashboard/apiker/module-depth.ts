/**
 * The module tree's depth cap, mirroring `ApikerTree.MaxDepth` in the backend
 * (1-based: a root module is depth 1). Keep the two in step when it changes.
 */
export const MAX_MODULE_DEPTH = 10

/**
 * Whether a module shown at this 0-based depth (what `flatten` returns) can
 * take a child: the child would sit at backend depth depth + 2, which the
 * backend refuses above MAX_MODULE_DEPTH.
 */
export function canNestUnder(depth: number): boolean {
  return depth + 2 <= MAX_MODULE_DEPTH
}
