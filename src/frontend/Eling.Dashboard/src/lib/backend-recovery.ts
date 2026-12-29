/**
 * Notices when the backend stops answering and says when it is back, so a page
 * that failed to load heals without a browser reload.
 *
 * Anything that finds the backend unreachable (apiFetch, the shared event
 * stream) calls `reportBackendDown`. A cheap health probe then runs until the
 * backend answers, and every subscriber is told once.
 */

import { DEMO_MODE } from "@/lib/demo/demo-mode"

export const PROBE_MS = 2_000
const PROBE_MAX_MS = 30_000
/** Going down again this soon after a recovery counts as the same trouble. */
const RELAPSE_MS = 60_000

const listeners = new Set<() => void>()
let epoch = 0
let probing = false
let relapses = 0
let recoveredAt = 0

/** How many times the backend came back since this page opened. */
export const backendEpoch = (): number => epoch

/** Calls back each time the backend answers again; the returned function stops it. */
export function subscribeBackendRecovery(listener: () => void): () => void {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

export function reportBackendDown(): void {
  // Demo mode has no backend to probe; a probe would only report failures for a server that is not there.
  if (DEMO_MODE) return
  if (probing) return
  probing = true
  // A health check that passes while a page still cannot load would otherwise
  // reload that page every few seconds, forever.
  relapses = Date.now() - recoveredAt < RELAPSE_MS ? relapses + 1 : 0
  setTimeout(() => void probe(), Math.min(PROBE_MAX_MS, PROBE_MS * 2 ** relapses))
}

async function probe(): Promise<void> {
  let ok = false
  try {
    ok = (await fetch("/api/health", { cache: "no-store" })).ok
  } catch {
    // Still down.
  }
  if (!ok) {
    setTimeout(() => void probe(), PROBE_MS)
    return
  }
  probing = false
  recoveredAt = Date.now()
  epoch++
  for (const listener of [...listeners]) listener()
}
