import type { ApikerRequest, ApikerSpecSource } from "./apiker-client"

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
