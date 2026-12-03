import type { ApikerHeader } from "./apiker-client"

/** One "Name: value" per line; the value may itself contain colons. */
export function parseHeaders(text: string): ApikerHeader[] | string {
  const headers: ApikerHeader[] = []
  for (const line of text.split("\n").map((l) => l.trim()).filter(Boolean)) {
    const at = line.indexOf(":")
    if (at <= 0) return `Header line needs the form "Name: value": ${line}`
    headers.push({ name: line.slice(0, at).trim(), value: line.slice(at + 1).trim() })
  }
  return headers
}

export function formatHeaders(headers: ApikerHeader[] | null | undefined): string {
  return (headers ?? []).map((h) => `${h.name}: ${h.value}`).join("\n")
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
    const closer = new Set([
      ...own.map((h) => lower(h.name)),
      ...chain.slice(0, index).flatMap((m) => (m.headers ?? []).map((h) => lower(h.name))),
    ])
    return [{
      ownerName: owner.name,
      headers: owner.headers.map((h) => ({ ...h, replaced: closer.has(lower(h.name)) })),
    }]
  }).reverse()
}
