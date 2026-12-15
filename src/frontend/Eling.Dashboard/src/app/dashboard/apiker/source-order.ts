/**
 * The ids with one entry moved by -1 (up) or 1 (down). The same array is
 * returned when the id is unknown or already at that edge, so a caller can
 * skip the request.
 */
export function movedIds(ids: string[], id: string, by: -1 | 1): string[] {
  const at = ids.indexOf(id)
  const to = at + by
  if (at < 0 || to < 0 || to >= ids.length) return ids
  const next = [...ids]
  ;[next[at], next[to]] = [next[to], next[at]]
  return next
}
