import type { ApikerSpecSource } from "./apiker-client"

export const MIN_SCHEDULE_MINUTES = 60

/**
 * The one reimport schedule a module's URL sources share. Old data may carry
 * a different schedule per source; this reads the one it means: on when any
 * source is on, with the first enabled interval, else the first stored one,
 * else the minimum.
 */
export function effectiveSchedule(specs: ApikerSpecSource[]): { enabled: boolean; intervalMinutes: number } {
  const url = specs.filter((spec) => spec.kind === "url")
  const enabled = url.filter((spec) => spec.scheduleEnabled)
  const interval = enabled.find((spec) => spec.intervalMinutes != null)?.intervalMinutes
    ?? url.find((spec) => spec.intervalMinutes != null)?.intervalMinutes
    ?? MIN_SCHEDULE_MINUTES
  return { enabled: enabled.length > 0, intervalMinutes: Math.max(MIN_SCHEDULE_MINUTES, interval) }
}
