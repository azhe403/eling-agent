/** Absolute http or https URL, the only form a spec source URL may hold. */
export function isHttpUrl(value: string): boolean {
  try {
    const url = new URL(value.trim())
    return url.protocol === "http:" || url.protocol === "https:"
  } catch {
    return false // Not a URL at all.
  }
}
