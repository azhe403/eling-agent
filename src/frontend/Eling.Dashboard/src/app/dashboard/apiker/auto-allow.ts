import type { ApikerAutoAllow } from "./apiker-client"

/**
 * What a temporary allow window covers, for display. A window written before
 * per-method grants has no method and reaches every method but DELETE, which
 * mirrors the server's rule.
 */
export function windowMethodLabel(window: Pick<ApikerAutoAllow, "method">): string {
  return window.method ? window.method.toUpperCase() : "all but DELETE"
}

/** Whole minutes left in a window, never below one while it is still listed. */
export function minutesLeft(expiresAt: string, now = Date.now()): number {
  return Math.max(1, Math.ceil((new Date(expiresAt).getTime() - now) / 60000))
}
