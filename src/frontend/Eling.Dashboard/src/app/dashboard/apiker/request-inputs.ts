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
  /** Free-form "a=1&b=2" added to the request. */
  extra: string
  body: string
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

export function emptyInputs(storedBody: string | null): RequestInputs {
  return { path: {}, query: {}, queryOff: {}, extra: "", body: storedBody ?? "" }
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
      if (entry === null || typeof entry !== "object" || Array.isArray(entry)) return []
      const value = entry as Record<string, unknown>
      return [[tabId, {
        path: stringRecord(value.path),
        query: stringRecord(value.query),
        queryOff: booleanRecord(value.queryOff),
        extra: typeof value.extra === "string" ? value.extra : "",
        body: typeof value.body === "string" ? value.body : "",
      } satisfies RequestInputs]]
    }))
}

/** The stored form of every tab's inputs; null when there is nothing to keep. */
export function serializeInputs(inputsByTab: Record<string, RequestInputs>): string | null {
  const entries = Object.entries(inputsByTab)
  return entries.length === 0 ? null : JSON.stringify(Object.fromEntries(entries))
}

function parseExtra(extra: string): Array<[string, string]> {
  return extra.split("&").filter(Boolean).map(splitPair).filter(([name]) => name !== "")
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
  for (const [name, value] of parseExtra(inputs.extra)) {
    query.push(`${encodeURIComponent(name)}=${encodeURIComponent(value)}`)
  }
  return query.length === 0 ? filledPath : `${filledPath}?${query.join("&")}`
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
    ...parseExtra(inputs.extra),
  ]) as Record<string, string>
  // Null means "use the stored body"; an emptied stored body must stay empty.
  const body = !showBody || (inputs.body === "" && !storedBody) ? null : inputs.body
  return { variables, query, body }
}
