import type { ApikerBodyType, ApikerFormField, ApikerStep } from "./apiker-client"

/** One editable form row. */
export type FormFieldInput = { name: string; value: string; enabled: boolean; isFile: boolean }

/** What the user typed for one open endpoint. Kept per tab, never saved. */
export type RequestInputs = {
  path: Record<string, string>
  /** Keyed by placeholder name. */
  query: Record<string, string>
  /**
   * Placeholder names switched off for this call. A name is absent when the
   * parameter is sent, so a freshly parsed request sends every one of them;
   * switching one off keeps its typed value but leaves it out of the URL and
   * the run payload, which is how a parameter is tried without and then put
   * back without retyping it.
   */
  queryOff: Record<string, boolean>
  /** Free-text description per parameter, keyed like query. */
  queryDesc: Record<string, string>
  body: string
  /** How the body is sent; null follows the stored step (or the old guess). */
  bodyType: ApikerBodyType | null
  /** The rows of an urlencoded or multipart body. */
  formFields: FormFieldInput[]
}

/** Whether a parsed query parameter is currently sent. */
export function isQueryOn(inputs: RequestInputs, key: string): boolean {
  // Optional-chained: a tab opened before this field existed keeps its old
  // inputs object, and a missing map means "nothing switched off".
  return inputs.queryOff?.[key] !== true
}

export type QueryParam = {
  /** The name sent on the wire. */
  label: string
  /** The "{{key}}" placeholder it fills. */
  key: string
}

// The server reads the same two forms: "{name}" in the path is a path
// parameter, and a query value "{{key}}" is optional input.
const PATH_PARAMETER = /(?<!\{)\{([^{}/?#]+)\}(?!\})/g
const PLACEHOLDER = /^\{\{([^{}]+)\}\}$/

function splitUrl(template: string): { path: string; pairs: string[] } {
  const at = template.indexOf("?")
  return at < 0
    ? { path: template, pairs: [] }
    : { path: template.slice(0, at), pairs: template.slice(at + 1).split("&").filter(Boolean) }
}

function splitPair(pair: string): [string, string] {
  const at = pair.indexOf("=")
  return at < 0 ? [pair, ""] : [pair.slice(0, at), pair.slice(at + 1)]
}

export function parseTemplate(template: string): { pathParams: string[]; queryParams: QueryParam[] } {
  const { path, pairs } = splitUrl(template)
  const queryParams = pairs.flatMap((pair) => {
    const [label, value] = splitPair(pair)
    const key = PLACEHOLDER.exec(value)?.[1]
    return key ? [{ label, key }] : []
  })
  return { pathParams: [...new Set([...path.matchAll(PATH_PARAMETER)].map((m) => m[1]))], queryParams }
}

export function emptyInputs(
  storedBody: string | null,
  stored?: { bodyType?: ApikerBodyType | null; formFields?: ApikerFormField[] | null } | null,
): RequestInputs {
  return {
    path: {}, query: {}, queryOff: {}, queryDesc: {},
    body: storedBody ?? "",
    bodyType: stored?.bodyType ?? null,
    formFields: (stored?.formFields ?? []).map((field) => ({
      name: field.name,
      value: field.value,
      enabled: field.enabled !== false,
      isFile: field.isFile === true,
    })),
  }
}

/**
 * The inputs of an open tab: what was remembered for it, else the stored
 * step's own body text, type and form fields (a curl import fills those).
 */
export function tabInputs(
  inputsByTab: Record<string, RequestInputs>,
  tabId: string,
  step: ApikerStep | null | undefined,
): RequestInputs | null {
  if (!step) return null
  return inputsByTab[tabId] ?? emptyInputs(step.body, step)
}

const BODY_TYPES: readonly ApikerBodyType[] = ["json", "text", "urlencoded", "multipart"]

function bodyTypeOf(value: unknown): ApikerBodyType | null {
  return typeof value === "string" && (BODY_TYPES as readonly string[]).includes(value)
    ? value as ApikerBodyType
    : null
}

function formFieldsOf(value: unknown): FormFieldInput[] {
  if (!Array.isArray(value)) return []
  return value.flatMap((row) => {
    if (row === null || typeof row !== "object") return []
    const entry = row as Record<string, unknown>
    if (typeof entry.name !== "string") return []
    return [{
      name: entry.name,
      value: typeof entry.value === "string" ? entry.value : "",
      enabled: entry.enabled !== false,
      isFile: entry.isFile === true,
    }]
  })
}

/** Changes one form row, or drops it when it is removed. */
export function patchFormField(inputs: RequestInputs, index: number, patch: Partial<FormFieldInput>): RequestInputs {
  return { ...inputs, formFields: inputs.formFields.map((field, at) => (at === index ? { ...field, ...patch } : field)) }
}

export function removeFormField(inputs: RequestInputs, index: number): RequestInputs {
  return { ...inputs, formFields: inputs.formFields.filter((_, at) => at !== index) }
}

/** Extra query parameters the user added beyond the template's placeholders, in typed order. */
export function extraQueryKeys(template: string, inputs: RequestInputs): string[] {
  const templateKeys = new Set(parseTemplate(template).queryParams.map((p) => p.key))
  return Object.keys(inputs.query).filter((name) => !templateKeys.has(name))
}

export type QueryValueType = "string" | "integer" | "boolean"

/** The type a value reads as, shown in the table; it never changes what is sent. */
export function parameterType(value: string): QueryValueType {
  const text = value.trim()
  if (/^(true|false)$/i.test(text)) return "boolean"
  if (/^-?\d+$/.test(text)) return "integer"
  return "string"
}

/** Renames an extra parameter, carrying its value, switch and description along. */
export function renameQueryParam(inputs: RequestInputs, from: string, to: string): RequestInputs {
  const name = to.trim()
  if (!name || name === from || inputs.query[name] !== undefined) return inputs
  const { [from]: value, ...restQuery } = inputs.query
  const { [from]: off, ...restOff } = inputs.queryOff
  const { [from]: desc, ...restDesc } = inputs.queryDesc
  return {
    ...inputs,
    query: value === undefined ? restQuery : { ...restQuery, [name]: value },
    queryOff: off === undefined ? restOff : { ...restOff, [name]: off },
    queryDesc: desc === undefined ? restDesc : { ...restDesc, [name]: desc },
  }
}

/** Drops an extra parameter with its switch and description. */
export function removeQueryParam(inputs: RequestInputs, name: string): RequestInputs {
  const without = (map: Record<string, string | boolean>) =>
    Object.fromEntries(Object.entries(map).filter(([key]) => key !== name))
  return {
    ...inputs,
    query: without(inputs.query) as Record<string, string>,
    queryOff: without(inputs.queryOff) as Record<string, boolean>,
    queryDesc: without(inputs.queryDesc) as Record<string, string>,
  }
}

/** Switches every named parameter on or off at once (the header's check/uncheck all). */
export function setAllQueryOn(inputs: RequestInputs, names: string[], on: boolean): RequestInputs {
  if (on) {
    const wanted = new Set(names)
    return {
      ...inputs,
      queryOff: Object.fromEntries(Object.entries(inputs.queryOff).filter(([key]) => !wanted.has(key))),
    }
  }
  return {
    ...inputs,
    queryOff: { ...inputs.queryOff, ...Object.fromEntries(names.map((name) => [name, true])) },
  }
}

function stringRecord(value: unknown): Record<string, string> {
  if (value === null || typeof value !== "object") return {}
  return Object.fromEntries(
    Object.entries(value as Record<string, unknown>)
      .filter(([, v]) => typeof v === "string")
      .map(([k, v]) => [k, v as string]))
}

function booleanRecord(value: unknown): Record<string, boolean> {
  if (value === null || typeof value !== "object") return {}
  return Object.fromEntries(
    Object.entries(value as Record<string, unknown>)
      .filter(([, v]) => v === true)
      .map(([k]) => [k, true]))
}

/**
 * Reads one stored inputs object - a tab's or a preset's - dropping anything
 * that is not a well-formed entry. A stored entry that predates a field gets
 * its empty default, so a shape change never makes the panel throw.
 */
export function parseInputsObject(value: unknown): RequestInputs | null {
  if (value === null || typeof value !== "object" || Array.isArray(value)) return null
  const entry = value as Record<string, unknown>
  return {
    path: stringRecord(entry.path),
    query: stringRecord(entry.query),
    queryOff: booleanRecord(entry.queryOff),
    queryDesc: stringRecord(entry.queryDesc),
    body: typeof entry.body === "string" ? entry.body : "",
    bodyType: bodyTypeOf(entry.bodyType),
    formFields: formFieldsOf(entry.formFields),
  }
}

/**
 * Reads the inputs remembered for this page, dropping anything that is not a
 * well-formed entry. A stored entry that predates a field gets its empty
 * default, so a shape change never makes the panel throw.
 */
export function parseStoredInputs(raw: string | null): Record<string, RequestInputs> {
  let stored: unknown
  try {
    stored = JSON.parse(raw ?? "{}")
  } catch {
    return {}
  }
  if (stored === null || typeof stored !== "object" || Array.isArray(stored)) return {}

  return Object.fromEntries(
    Object.entries(stored as Record<string, unknown>).flatMap(([tabId, entry]) => {
      const inputs = parseInputsObject(entry)
      return inputs === null ? [] : [[tabId, inputs]]
    }))
}

/** The stored form of every tab's inputs; null when there is nothing to keep. */
export function serializeInputs(inputsByTab: Record<string, RequestInputs>): string | null {
  const entries = Object.entries(inputsByTab)
  return entries.length === 0 ? null : JSON.stringify(Object.fromEntries(entries))
}

/**
 * The inputs of tabs that are still open. A tab pruned away - a deleted
 * request, a preset replaced by a reimport - must not be written back to
 * inputs.json, where its id would otherwise live on forever. The same object
 * comes back when nothing was dropped, so no save is re-armed needlessly.
 */
export function pruneInputs(
  inputsByTab: Record<string, RequestInputs>,
  liveTabIds: ReadonlySet<string>,
): Record<string, RequestInputs> {
  const kept = Object.entries(inputsByTab).filter(([id]) => liveTabIds.has(id))
  if (kept.length === Object.keys(inputsByTab).length) return inputsByTab
  return Object.fromEntries(kept)
}

/** The path or URL as it will be sent, before the base URL is put in front. */
export function previewUrl(template: string, inputs: RequestInputs): string {
  const { path, pairs } = splitUrl(template)
  const filledPath = path.replace(PATH_PARAMETER, (whole, name: string) =>
    inputs.path[name]?.trim() ? encodeURIComponent(inputs.path[name]) : whole)
  const query = pairs.flatMap((pair) => {
    const [label, value] = splitPair(pair)
    const key = PLACEHOLDER.exec(value)?.[1]
    if (!key) return [pair]
    if (!isQueryOn(inputs, key)) return []
    return inputs.query[key] ? [`${label}=${encodeURIComponent(inputs.query[key])}`] : []
  })
  // Parameters added by hand go after the template's own, in the order typed.
  const extras = extraQueryKeys(template, inputs).flatMap((name) => {
    const value = inputs.query[name]
    return isQueryOn(inputs, name) && value ? [`${encodeURIComponent(name)}=${encodeURIComponent(value)}`] : []
  })
  const all = [...query, ...extras]
  return all.length === 0 ? filledPath : `${filledPath}?${all.join("&")}`
}

export function missingPathParams(template: string, inputs: RequestInputs): string[] {
  return parseTemplate(template).pathParams.filter((name) => !inputs.path[name]?.trim())
}

/** The per-call values for the run endpoint. */
export function buildRun(template: string, inputs: RequestInputs, showBody: boolean, storedBody: string | null) {
  const { pathParams, queryParams } = parseTemplate(template)
  const variables = Object.fromEntries(pathParams.map((name) => [name, inputs.path[name] ?? ""]))
  const query = Object.fromEntries([
    ...queryParams.flatMap(({ key }) =>
      isQueryOn(inputs, key) && inputs.query[key] ? [[key, inputs.query[key]]] : []),
    ...extraQueryKeys(template, inputs).flatMap((name) => {
      const value = inputs.query[name]
      return isQueryOn(inputs, name) && value ? [[name, value]] : []
    }),
  ]) as Record<string, string>
  // Null means "use the stored body"; an emptied stored body must stay empty.
  const body = !showBody || (inputs.body === "" && !storedBody) ? null : inputs.body
  return { variables, query, body, bodyType: inputs.bodyType, formFields: inputs.formFields }
}
