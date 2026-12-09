export const MODULE_SECTIONS = ["general", "headers", "source", "environments"] as const

export type ModuleSection = (typeof MODULE_SECTIONS)[number]

export type OpenTab = {
  id: string
  name: string
  moduleId: string | null
  /** The section a module settings tab is showing. */
  section?: ModuleSection
  /** Set on a preset sub tab: the id of the request tab it belongs to. */
  parentId?: string
}

export function serializeTabs(tabs: OpenTab[]): string | null {
  return tabs.length === 0 ? null : JSON.stringify(tabs)
}

/**
 * A preset sub tab id. Request, scratch and preset ids have no "::" in them,
 * so the parent can always be read back from the prefix.
 */
export function childTabId(requestId: string, presetId: string): string {
  return `${requestId}::${presetId}`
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
  const tabs = stored.flatMap((entry: Partial<OpenTab> | null) => {
    const { id, name, moduleId, section, parentId } = entry ?? {}
    if (typeof id !== "string" || typeof name !== "string" || seen.has(id)) return []
    if (moduleId !== null && typeof moduleId !== "string") return []
    seen.add(id)
    return [{
      id,
      name,
      moduleId,
      ...(section && MODULE_SECTIONS.includes(section) ? { section } : {}),
      ...(typeof parentId === "string" ? { parentId } : {}),
    }]
  })

  // A child only means something under a stored parent. An id of the form
  // <parent>::<child> is a child, and a child without its parent is dropped;
  // any other stale parentId is simply cleaned off a normal tab.
  const ids = new Set(tabs.map((t) => t.id))
  return tabs.flatMap((t) => {
    if (!t.parentId || (ids.has(t.parentId) && t.parentId !== t.id)) return [t]
    if (t.id.startsWith(`${t.parentId}::`)) return []
    const cleaned = { ...t }
    delete cleaned.parentId
    return [cleaned]
  })
}

/**
 * The tabs still meaningful after a reload: a top-level tab follows the loaded
 * names, a child follows its preset and closes with its parent.
 */
export function pruneTabs(
  tabs: OpenTab[],
  names: ReadonlyMap<string, string>,
  childNames: ReadonlyMap<string, string>,
  owners: ReadonlyMap<string, string | null>,
): OpenTab[] {
  return tabs
    .filter((t) => (t.parentId ? names.has(t.parentId) && childNames.has(t.id) : names.has(t.id)))
    .map((t) => (t.parentId
      ? { ...t, name: childNames.get(t.id) ?? t.name, moduleId: owners.get(t.parentId) ?? null }
      : { ...t, name: names.get(t.id) ?? t.name }))
}

/**
 * Which tab to show after `closed` are gone. A closed sub tab hands over to its
 * parent (the request the user was just inside); otherwise the last tab wins.
 */
export function fallbackTabId(tabs: OpenTab[], closed: ReadonlySet<string>, active: OpenTab | null): string {
  const remaining = tabs.filter((t) => !closed.has(t.id))
  const parent = active?.parentId ? remaining.find((t) => t.id === active.parentId) : undefined
  return parent?.id ?? remaining.at(-1)?.id ?? ""
}
