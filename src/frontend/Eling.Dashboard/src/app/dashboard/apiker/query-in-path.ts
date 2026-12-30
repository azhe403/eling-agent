import type { ApikerPathParam, ApikerPathView, ApikerPathViewRequest, ApikerQueryInPath } from "./apiker-client"

/** The query rows that are part of the path itself, not placeholders. */
export function literalParams(params: ApikerPathParam[]): ApikerPathParam[] {
  return params.filter((param) => !param.isPlaceholder)
}

/** The text before the query string. */
export function pathOnly(pathOrUrl: string): string {
  const at = pathOrUrl.indexOf("?")
  return at < 0 ? pathOrUrl : pathOrUrl.slice(0, at)
}

/** What to send for a draft typed in the path field: bare paths keep the existing rows under fields. */
export function draftRequest(draft: string, setting: ApikerQueryInPath, view: ApikerPathView): ApikerPathViewRequest {
  if (setting === "fields" && !draft.includes("?")) return { path: draft, params: view.params }
  return { pathOrUrl: draft }
}

/** The request for a change to the rows: the path is the query-free part of the view. */
export function rowsRequest(view: ApikerPathView, params: ApikerPathParam[]): ApikerPathViewRequest {
  return { path: pathOnly(view.pathOrUrl), params }
}

export function replaceRow(params: ApikerPathParam[], index: number, patch: Partial<ApikerPathParam>): ApikerPathParam[] {
  return params.map((param, at) => (at === index ? { ...param, ...patch } : param))
}

export function removeRow(params: ApikerPathParam[], index: number): ApikerPathParam[] {
  return params.filter((_, at) => at !== index)
}
