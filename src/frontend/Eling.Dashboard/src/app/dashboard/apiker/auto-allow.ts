import type { ApikerAutoAllow } from "./apiker-client"

/**
 * What a temporary allow window covers, for display. A window written before
 * per-method grants has no method and reaches every method but DELETE, which
 * mirrors the server's rule.
 */
export function windowMethodLabel(window: Pick<ApikerAutoAllow, "method">): string {
  return window.method ? window.method.toUpperCase() : "all but DELETE"
}
