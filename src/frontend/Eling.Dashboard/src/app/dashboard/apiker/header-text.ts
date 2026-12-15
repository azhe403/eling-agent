import type { ApikerHeader } from "./apiker-client"

/** One "Name: value" per line; the value may itself contain colons. */
export function parseHeaders(text: string, previous?: ApikerHeader[] | null): ApikerHeader[] | string {
  const headers: ApikerHeader[] = []
  for (const line of text.split("\n").map((l) => l.trim()).filter(Boolean)) {
    const at = line.indexOf(":")
    if (at <= 0) return `Header line needs the form "Name: value": ${line}`
    const name = line.slice(0, at).trim()
    const value = line.slice(at + 1).trim()
    if (previous == null) {
      headers.push({ name, value })
    } else {
      // The raw editor cannot show enabled or conditions; keep the previous
      // ones for the same name.
      const match = previous.find((h) => h.name.toLowerCase() === name.toLowerCase())
      headers.push(match === undefined ? { name, value } : {
        name,
        value,
        enabled: match.enabled !== false,
        ...(match.onlyInEnvironments?.length ? { onlyInEnvironments: match.onlyInEnvironments } : {}),
        ...(match.exceptInEnvironments?.length ? { exceptInEnvironments: match.exceptInEnvironments } : {}),
      })
    }
  }
  return headers
}

export function formatHeaders(headers: ApikerHeader[] | null | undefined): string {
  return (headers ?? []).map((h) => `${h.name}: ${h.value}`).join("\n")
}

/** An HTTP header value must stay on one line, even in the Monaco long-value editor. */
export function headerValueHasLineBreak(value: string): boolean {
  return /[\r\n]/.test(value)
}

export type HeaderDraft = {
  name: string
  value: string
  enabled: boolean
  /** Apply only in this environment; empty means everywhere. */
  onlyIn?: string
  /** Never apply in this environment; wins over onlyIn. */
  exceptIn?: string
}

/** "only: Staging · except: Dev" for a conditional header, or null when it always applies. */
export function conditionLabel(header: Pick<ApikerHeader, "onlyInEnvironments" | "exceptInEnvironments">): string | null {
  const parts: string[] = []
  if (header.onlyInEnvironments?.length) parts.push(`only: ${header.onlyInEnvironments.join(", ")}`)
  if (header.exceptInEnvironments?.length) parts.push(`except: ${header.exceptInEnvironments.join(", ")}`)
  return parts.length > 0 ? parts.join(" · ") : null
}

export function headersToDraft(headers: ApikerHeader[] | null | undefined): HeaderDraft[] {
  return (headers ?? []).map((header) => {
    const onlyIn = header.onlyInEnvironments?.[0] ?? ""
    const exceptIn = header.exceptInEnvironments?.[0] ?? ""
    return {
      name: header.name,
      value: header.value,
      enabled: header.enabled !== false,
      ...(onlyIn ? { onlyIn } : {}),
      ...(exceptIn ? { exceptIn } : {}),
    }
  })
}

/** Turns editable rows into stored headers; a completely empty row is ignored. */
export function draftToHeaders(draft: HeaderDraft[]): ApikerHeader[] | string {
  const headers: ApikerHeader[] = []
  for (const row of draft) {
    const name = row.name.trim()
    const value = row.value.trim()
    if (!name && !value) continue
    if (!name) return "A header needs a name"
    const onlyIn = row.onlyIn?.trim()
    const exceptIn = row.exceptIn?.trim()
    headers.push({
      name,
      value,
      enabled: row.enabled !== false,
      ...(onlyIn ? { onlyInEnvironments: [onlyIn] } : {}),
      ...(exceptIn ? { exceptInEnvironments: [exceptIn] } : {}),
    })
  }
  return headers
}

export function draftIsDirty(stored: ApikerHeader[] | null | undefined, draft: HeaderDraft[]): boolean {
  const cleaned = draftToHeaders(draft)
  if (typeof cleaned === "string") return true
  const before = headersToDraft(stored)
  if (before.length !== cleaned.length) return true
  return cleaned.some((header, index) =>
    header.name !== before[index].name ||
    header.value !== before[index].value ||
    (header.enabled !== false) !== before[index].enabled ||
    (header.onlyInEnvironments?.[0] ?? "") !== (before[index].onlyIn ?? "") ||
    (header.exceptInEnvironments?.[0] ?? "") !== (before[index].exceptIn ?? ""))
}

type ModuleHeaders = { id: string; name: string; parentId: string | null; headers?: ApikerHeader[] | null }

export type InheritedGroup = {
  ownerName: string
  headers: Array<ApikerHeader & { replaced: boolean }>
}

/**
 * The headers a module receives from its ancestors, outermost first. A header is
 * marked replaced when a nearer module, or the module itself, sets the same name.
 */
export function inheritedHeaders(
  moduleId: string,
  modules: Record<string, ModuleHeaders | undefined>,
  own: ApikerHeader[],
): InheritedGroup[] {
  const chain: ModuleHeaders[] = []
  let at = modules[moduleId]?.parentId ?? null
  while (at !== null && !chain.some((m) => m.id === at)) {
    const owner = modules[at]
    if (!owner) break
    chain.push(owner)
    at = owner.parentId
  }

  const lower = (name: string) => name.toLowerCase()
  // `chain` is nearest first, so everything before an ancestor sits closer to the module.
  return chain.flatMap((owner, index) => {
    if (!owner.headers?.length) return []
    // Only enabled headers replace; a disabled nearer header no longer shadows this one.
    const closer = new Set([
      ...own.filter((h) => h.enabled !== false).map((h) => lower(h.name)),
      ...chain.slice(0, index).flatMap((m) => (m.headers ?? []).filter((h) => h.enabled !== false).map((h) => lower(h.name))),
    ])
    return [{
      ownerName: owner.name,
      headers: owner.headers.map((h) => ({ ...h, replaced: closer.has(lower(h.name)) })),
    }]
  }).reverse()
}
