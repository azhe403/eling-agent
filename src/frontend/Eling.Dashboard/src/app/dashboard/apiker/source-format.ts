/** A timestamp for display; a missing one reads as "never". */
export function formatTime(value: string | null) {
  return value ? new Date(value).toLocaleString() : "never"
}
