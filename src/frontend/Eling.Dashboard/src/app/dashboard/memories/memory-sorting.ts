/**
 * The order the memory list is drawn in. The backend applies it
 * (`?sort=&order=`), so nothing here touches the rows. As on the connection
 * list, "asc" is a column's natural order: a date reads newest first, a type
 * reads A to Z; "desc" is the mirror of it.
 */
export const MEMORY_SORT_KEYS = ["updated", "created", "type"] as const

export type MemorySortKey = (typeof MEMORY_SORT_KEYS)[number]

export type MemorySort = {
  readonly key: MemorySortKey
  readonly order: "asc" | "desc"
}

export const DEFAULT_MEMORY_SORT: MemorySort = { key: "updated", order: "asc" }

/** What the control says for each key, and for each direction of it. */
export const MEMORY_SORT_COPY: Record<
  MemorySortKey,
  { label: string; asc: string; desc: string }
> = {
  updated: { label: "Updated", asc: "Newest first", desc: "Oldest first" },
  created: { label: "Created", asc: "Newest first", desc: "Oldest first" },
  type: { label: "Type", asc: "A to Z", desc: "Z to A" },
}

/** An unknown key is the default sort, not an error. */
export function parseMemorySort(
  key: string | null,
  order: string | null,
): MemorySort {
  if (!(MEMORY_SORT_KEYS as readonly string[]).includes(key ?? "")) {
    return DEFAULT_MEMORY_SORT
  }
  return { key: key as MemorySortKey, order: order === "desc" ? "desc" : "asc" }
}

export function memorySortQuery(sort: MemorySort): string {
  return `sort=${sort.key}&order=${sort.order}`
}

/** For the address bar: the default stays out, so a plain link stays clean. */
export function memorySortUrlQuery(sort: MemorySort): string {
  const isDefault =
    sort.key === DEFAULT_MEMORY_SORT.key &&
    sort.order === DEFAULT_MEMORY_SORT.order
  return isDefault ? "" : memorySortQuery(sort)
}
