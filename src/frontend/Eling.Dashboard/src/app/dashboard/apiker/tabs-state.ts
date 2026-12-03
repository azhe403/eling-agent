export const MODULE_SECTIONS = ["general", "headers", "source", "environments"] as const

export type ModuleSection = (typeof MODULE_SECTIONS)[number]

export type OpenTab = {
  id: string
  name: string
  moduleId: string | null
  /** The section a module settings tab is showing. */
  section?: ModuleSection
}

export function serializeTabs(tabs: OpenTab[]): string | null {
  return tabs.length === 0 ? null : JSON.stringify(tabs)
}

/** Reads saved tabs, dropping anything that is not a well-formed, unique tab. */
export function parseStoredTabs(raw: string | null): OpenTab[] {
  let stored: unknown
  try {
    stored = JSON.parse(raw ?? "[]")
  } catch {
    return []
  }
  if (!Array.isArray(stored)) return []

  const seen = new Set<string>()
  return stored.flatMap((entry: Partial<OpenTab> | null) => {
    const { id, name, moduleId, section } = entry ?? {}
    if (typeof id !== "string" || typeof name !== "string" || seen.has(id)) return []
    if (moduleId !== null && typeof moduleId !== "string") return []
    seen.add(id)
    return [{ id, name, moduleId, ...(section && MODULE_SECTIONS.includes(section) ? { section } : {}) }]
  })
}
