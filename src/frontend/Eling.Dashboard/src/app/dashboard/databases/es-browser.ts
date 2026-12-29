/**
 * The Elasticsearch index browser: the labels and the keys of the tree rows,
 * the visibility rule for the system indices, and the date families the list
 * folds.
 *
 * Everything here is pure - the decisions about which index a row names and
 * which indices the tree draws can be tested without a server and without a
 * cluster.
 */

import type { ElasticsearchDataView, ElasticsearchIndexInfo } from "./types"

/**
 * The label a tree row shows for an index: the index name itself. The
 * subtitle carries the stats, so the name is all the row needs.
 */
export const esIndexLabel = (index: string): string => index

/**
 * How many documents an index holds, spelled out; a count the cluster withheld shows nothing.
 */
export const esIndexDocs = (count: number | null): string => (count === null ? "" : `${count} docs`)

/**
 * The key that names one index tab: per connection and per index, so two
 * tabs of one connection are two different views.
 */
export const esTabKey = (connId: string, index: string): string => `${connId}:${index}`

/** The index string a family tab opens: its member names, joined, never a wildcard. */
export const esFamilyTarget = (indices: ElasticsearchIndexInfo[]): string =>
  indices.map((index) => index.name).join(",")

/**
 * The indices to draw: the server's list minus the system indices, unless
 * the reader asked for them.
 *
 * System indices are the dot-prefixed ones (`.security-7`, `.kibana_...`);
 * the tree hides them by default so an everyday cluster reads like an
 * everyday one. A name that is dotted without leading to a dot is an
 * ordinary index and stays.
 */
export const visibleIndices = (
  indices: ElasticsearchIndexInfo[],
  includeSystem: boolean,
): ElasticsearchIndexInfo[] =>
  includeSystem ? indices : indices.filter((index) => !index.name.startsWith("."))

/**
 * The indices with the document counts the family reads filled in. A count
 * the list already has stays; a missing one takes the counted value, if any.
 */
export const applyDocCounts = (
  indices: ElasticsearchIndexInfo[],
  counts: Record<string, number>,
): ElasticsearchIndexInfo[] =>
  indices.map((index) =>
    index.docsCount === null && counts[index.name] !== undefined
      ? { ...index, docsCount: counts[index.name] }
      : index
  )

/** The date an index name carries: its key, with the date written as its format, and the digits of the date. */
export interface EsIndexDate {
  /** The name with the date written as its format and a rollover number as NNNNNN: `app-yyyy.MM.dd`. */
  key: string
  /** The digits of the date, newest-sortable: `20261223` or `202612`. */
  date: string
  /** The display label: the name with the date and any rollover number replaced by `*`, as `app-*`. */
  label: string
}

interface DateParts {
  year: string
  month: string
  day?: string
  format: string
  rollover: boolean
}

/**
 * The date shapes of an index name; the year is 19xx or 20xx, so `7.17.0` is no date.
 * The last group of each pattern is the rollover number.
 */
const DATE_SHAPES: { pattern: RegExp; parts: (m: RegExpExecArray) => DateParts }[] = [
  {
    pattern: /(?<!\d)((?:19|20)\d{2})([.-])(\d{2})\2(\d{2})(-\d{6})?(?!\d)/,
    parts: (m) => ({
      year: m[1],
      month: m[3],
      day: m[4],
      format: `yyyy${m[2]}MM${m[2]}dd`,
      rollover: m[5] !== undefined,
    }),
  },
  {
    pattern: /(?<!\d)((?:19|20)\d{2})(\d{2})(\d{2})(-\d{6})?(?!\d)/,
    parts: (m) => ({ year: m[1], month: m[2], day: m[3], format: "yyyyMMdd", rollover: m[4] !== undefined }),
  },
  {
    pattern: /(?<!\d)((?:19|20)\d{2})([.-])(\d{2})(-\d{6})?(?![.\d])/,
    parts: (m) => ({ year: m[1], month: m[3], format: `yyyy${m[2]}MM`, rollover: m[4] !== undefined }),
  },
]

/**
 * The date an index name carries (`app-2026.12.23-000001` reads as `app-yyyy.MM.dd-NNNNNN`).
 * A month or day out of range is no date.
 */
export const parseEsIndexDate = (name: string): EsIndexDate | null => {
  for (const shape of DATE_SHAPES) {
    const match = shape.pattern.exec(name)
    if (!match) continue
    const parts = shape.parts(match)
    const month = Number(parts.month)
    const day = parts.day === undefined ? 1 : Number(parts.day)
    if (month < 1 || month > 12 || day < 1 || day > 31) return null
    const start = match.index
    const label = parts.format + (parts.rollover ? "-NNNNNN" : "")
    const rest = name.slice(start + match[0].length)
    return {
      key: name.slice(0, start) + label + rest,
      date: parts.year + parts.month + (parts.day ?? ""),
      label: name.slice(0, start) + "*" + rest,
    }
  }
  return null
}

/** One row of the grouped index list: a lone index, or a family of two or more sharing a key. */
export type EsIndexEntry =
  | { kind: "index"; index: ElasticsearchIndexInfo }
  | { kind: "group"; key: string; label: string; indices: ElasticsearchIndexInfo[]; docsCount: number | null }

/** The name a list entry sorts by: an index's name, a family's key. */
const entryName = (entry: EsIndexEntry): string => (entry.kind === "index" ? entry.index.name : entry.label)

/**
 * The index list with the dated families folded: one key, one family; a family
 * of one stays a plain row. Entries keep the order by name, newest member first.
 */
export const groupIndicesByDate = (
  indices: ElasticsearchIndexInfo[],
  foldSingles = false,
): EsIndexEntry[] => {
  const families = new Map<string, { date: string; label: string; index: ElasticsearchIndexInfo }[]>()
  const entries: EsIndexEntry[] = []
  for (const index of indices) {
    const parsed = parseEsIndexDate(index.name)
    if (!parsed) {
      entries.push({ kind: "index", index })
      continue
    }
    const family = families.get(parsed.key) ?? []
    family.push({ date: parsed.date, label: parsed.label, index })
    families.set(parsed.key, family)
  }
  for (const [key, family] of families) {
    if (family.length === 1 && !foldSingles) {
      entries.push({ kind: "index", index: family[0].index })
      continue
    }
    const newestFirst = [...family].sort((a, b) =>
      a.date !== b.date ? (a.date < b.date ? 1 : -1) : a.index.name < b.index.name ? 1 : -1
    )
    entries.push({
      kind: "group",
      key,
      label: family[0].label,
      indices: newestFirst.map((item) => item.index),
      // A total with any withheld member is withheld too: a partial sum would read as a count.
      docsCount: family.some((item) => item.index.docsCount === null)
        ? null
        : family.reduce((sum, item) => sum + (item.index.docsCount ?? 0), 0),
    })
  }
  return entries.sort((a, b) => {
    const x = entryName(a)
    const y = entryName(b)
    return x < y ? -1 : x > y ? 1 : 0
  })
}

/**
 * The indices whose name contains the query, ignoring case; applied before grouping.
 */
export const filterIndicesByQuery = (indices: ElasticsearchIndexInfo[], query: string): ElasticsearchIndexInfo[] => {
  const needle = query.trim().toLowerCase()
  return needle === "" ? indices : indices.filter((index) => index.name.toLowerCase().includes(needle))
}

/** A piece of a label: plain text, or the part the search matched. */
export type EsTextPart = { text: string; match: boolean }

/**
 * Splits a label around the case-insensitive matches of the query, so the
 * list can highlight them. No query, or no match, is one plain piece.
 */
export const highlightParts = (text: string, query: string): EsTextPart[] => {
  const needle = query.trim().toLowerCase()
  if (needle === "") return [{ text, match: false }]
  const lower = text.toLowerCase()
  const parts: EsTextPart[] = []
  let from = 0
  let at = lower.indexOf(needle)
  while (at !== -1) {
    if (at > from) parts.push({ text: text.slice(from, at), match: false })
    parts.push({ text: text.slice(at, at + needle.length), match: true })
    from = at + needle.length
    at = lower.indexOf(needle, from)
  }
  if (from < text.length) parts.push({ text: text.slice(from), match: false })
  return parts.length > 0 ? parts : [{ text, match: false }]
}

/**
 * The data views whose name or pattern contains the query, ignoring case; an empty query keeps all.
 * A data view opens its pattern as one target, so the pattern is what a click sends.
 */
export const filterDataViews = (views: ElasticsearchDataView[], query: string): ElasticsearchDataView[] => {
  const needle = query.trim().toLowerCase()
  if (needle === "") return views
  return views.filter(
    (view) => view.name.toLowerCase().includes(needle) || view.pattern.toLowerCase().includes(needle),
  )
}
