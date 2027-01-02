/** How a run's documents are laid out: one row each, or one JSON block each. */
export type MongoLayout = "table" | "json"

const LAYOUT_KEY = "eling.mongo.layout"

/** The most columns the table draws. The rest of a very wide document stays readable in its JSON. */
export const MONGO_MAX_COLUMNS = 100

/** The most characters one cell shows. An opened row has the whole value. */
export const MONGO_MAX_CELL = 200

/** The layout chosen last in this browser; the table when none was, or when storage is not available. */
export const readMongoLayout = (): MongoLayout => {
  try {
    return window.localStorage.getItem(LAYOUT_KEY) === "json" ? "json" : "table"
  } catch {
    return "table"
  }
}

export const saveMongoLayout = (layout: MongoLayout): void => {
  try {
    window.localStorage.setItem(LAYOUT_KEY, layout)
  } catch {
    // Storage is blocked or full: the choice still holds for this panel.
  }
}

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value)

/** Every top-level field of the documents, `_id` first and the others in the order they are first seen. */
export const mongoColumns = (documents: readonly unknown[]): string[] => {
  const names = new Set<string>()
  for (const doc of documents) {
    if (isRecord(doc)) for (const name of Object.keys(doc)) names.add(name)
  }
  return names.delete("_id") ? ["_id", ...names] : [...names]
}

/** The plain text of an Extended JSON scalar such as `{"$oid": "…"}`, or null when the value is not one. */
const scalarText = (value: Record<string, unknown>): string | null => {
  const keys = Object.keys(value)
  if (keys.length !== 1) return null
  const inner = value[keys[0]]
  switch (keys[0]) {
    case "$oid":
    case "$numberLong":
    case "$numberDecimal":
    case "$numberDouble":
    case "$uuid":
      return typeof inner === "string" ? inner : null
    case "$date":
      if (typeof inner === "string") return inner
      // A date outside the years 1970-9999 arrives as milliseconds.
      return isRecord(inner) && typeof inner.$numberLong === "string" ? `${inner.$numberLong} ms` : null
    default:
      return null
  }
}

/** One cell: `missing` when the document has no such field, which is not the same as a stored null. */
export type MongoCell = { kind: "missing" | "null" | "value" | "nested"; text: string }

const clip = (text: string): string => (text.length > MONGO_MAX_CELL ? `${text.slice(0, MONGO_MAX_CELL)}…` : text)

export const mongoCell = (doc: unknown, column: string): MongoCell => {
  if (!isRecord(doc) || !Object.hasOwn(doc, column)) return { kind: "missing", text: "" }
  const value = doc[column]
  if (value === null) return { kind: "null", text: "null" }
  if (typeof value !== "object") return { kind: "value", text: clip(String(value)) }
  const scalar = isRecord(value) ? scalarText(value) : null
  return scalar !== null ? { kind: "value", text: clip(scalar) } : { kind: "nested", text: clip(JSON.stringify(value)) }
}
