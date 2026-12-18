/**
 * Health of a job's own endpoint, when its command names a local port. The
 * process status is not touched: a Running job can answer 500, and a Lost one
 * can still hold a socket. The standard paths are tried in order, and the
 * caller only asks while the job is visible.
 */

export type HealthProbe = {
  kind: "ok" | "unreachable" | "non-2xx"
  /** The last path that was tried (or the one that answered). */
  path: string
  status?: number
}

export const HEALTH_PATHS = ["/hc", "/health", "/healthz"] as const

const EXPLICIT_URL = /https?:\/\/([a-z0-9.-]+|\*|\[[0-9a-f:]+\]):(\d{2,5})/i
const LOOPBACK_PORT = /(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\*):(\d{2,5})\b/i
const PORT_FLAG = /(?:--port[= ]|-p\s|--urls[= ]\S*?:)(\d{2,5})\b/i

/** The local base URL a command serves on, or null when it names no port. */
export function parseHealthUrl(command: string): string | null {
  const explicit = EXPLICIT_URL.exec(command)
  if (explicit) {
    return `http://${normalizeHost(explicit[1])}:${explicit[2]}`
  }

  const loopback = LOOPBACK_PORT.exec(command)
  if (loopback) {
    return `http://127.0.0.1:${loopback[1]}`
  }

  const flag = PORT_FLAG.exec(command)
  return flag ? `http://127.0.0.1:${flag[1]}` : null
}

function normalizeHost(host: string): string {
  return host === "*" || host === "0.0.0.0" ? "127.0.0.1" : host
}

/**
 * Tries /hc, /health and /healthz in order. A 2xx wins; otherwise the last
 * answer is reported (non-2xx) or, when nothing answered at all, unreachable.
 */
export async function probeJobHealth(
  baseUrl: string,
  fetchImpl: typeof fetch = fetch,
  signal?: AbortSignal,
): Promise<HealthProbe> {
  let last: HealthProbe = { kind: "unreachable", path: HEALTH_PATHS[0] }
  for (const path of HEALTH_PATHS) {
    try {
      const response = await fetchImpl(`${baseUrl}${path}`, { signal, cache: "no-store" })
      if (response.ok) {
        return { kind: "ok", path, status: response.status }
      }

      last = { kind: "non-2xx", path, status: response.status }
    } catch {
      // Not reachable on this path (server down, or the browser blocked it);
      // the next standard path may still answer.
    }
  }

  return last
}
