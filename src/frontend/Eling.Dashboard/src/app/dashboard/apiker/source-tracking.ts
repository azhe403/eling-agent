import type { ApikerRequest, ApikerSpecSource } from "./apiker-client"
import type { RequestInputs } from "./request-inputs"

/**
 * Whether a request's stored definition is owned by a URL OpenAPI source: the
 * source refreshes on schedule and a reimport can overwrite it. A file source
 * is deliberate to reimport, and a manual request is owned by nobody, so both
 * are safe to edit.
 */
export function isTrackedByUrlSource(
  request: Pick<ApikerRequest, "source"> | undefined,
  source: Pick<ApikerSpecSource, "kind"> | undefined,
): boolean {
  return request?.source === "openapi" && source?.kind === "url"
}

// One stable text per inputs object: record keys are sorted so typing a value
// and emptying it again reads the same, whatever order the keys were added in.
function canonical(inputs: RequestInputs): string {
  const sorted = (record: Record<string, string | boolean>) =>
    Object.keys(record).sort().map((key) => [key, record[key]])
  return JSON.stringify([
    sorted(inputs.path),
    sorted(inputs.query),
    sorted(inputs.queryOff),
    sorted(inputs.queryDesc),
    inputs.body,
    inputs.bodyType,
    inputs.formFields.map((field) => [field.name, field.value, field.enabled, field.isFile]),
  ])
}

/**
 * Whether an open tab carries local edits: what was typed there differs from
 * what the request stores. No remembered inputs means nothing was changed yet,
 * so merely opening a request is never an edit.
 */
export function hasLocalEdits(inputs: RequestInputs | undefined, stored: RequestInputs): boolean {
  return inputs !== undefined && canonical(inputs) !== canonical(stored)
}
