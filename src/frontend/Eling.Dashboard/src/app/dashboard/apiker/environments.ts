import type { ApikerEnvironment, ApikerModule } from "./apiker-client"

export type EffectiveEnvironment = {
  environment: ApikerEnvironment
  /** The module that owns it: the module itself or one of its ancestors. */
  ownerId: string
}

/** The module followed by its ancestors, nearest first. */
function moduleChain(moduleId: string, moduleById: Record<string, ApikerModule | undefined>): string[] {
  const chain = new Set<string>()
  let id: string | null = moduleId
  while (id !== null && !chain.has(id)) {
    chain.add(id)
    id = moduleById[id]?.parentId ?? null
  }
  return [...chain]
}

/** The default a run uses: the module's own, otherwise the nearest ancestor's. */
export function effectiveEnvironment(
  moduleId: string,
  moduleById: Record<string, ApikerModule | undefined>,
  environmentsByModule: Record<string, ApikerEnvironment[]>,
): EffectiveEnvironment | null {
  for (const id of moduleChain(moduleId, moduleById)) {
    const environment = environmentsByModule[id]?.find((e) => e.isDefault)
    if (environment) return { environment, ownerId: id }
  }
  return null
}

/** Every environment name the module can run with; the nearest owner wins, as on the server. */
export function availableEnvironments(
  moduleId: string,
  moduleById: Record<string, ApikerModule | undefined>,
  environmentsByModule: Record<string, ApikerEnvironment[]>,
): EffectiveEnvironment[] {
  const byName = new Map<string, EffectiveEnvironment>()
  for (const ownerId of moduleChain(moduleId, moduleById)) {
    for (const environment of environmentsByModule[ownerId] ?? []) {
      const key = environment.name.toLowerCase()
      if (!byName.has(key)) byName.set(key, { environment, ownerId })
    }
  }
  return [...byName.values()]
}

/** The option matching a chosen name, if this module has it. */
export function findEnvironment(options: EffectiveEnvironment[], name: string): EffectiveEnvironment | undefined {
  return options.find((o) => o.environment.name.toLowerCase() === name.toLowerCase())
}

const ABSOLUTE = /^https?:\/\//i

/** Mirrors the server's join; null when there is no base URL to complete the path. */
export function requestUrl(pathOrUrl: string, environment: ApikerEnvironment | undefined): string | null {
  if (ABSOLUTE.test(pathOrUrl)) return pathOrUrl
  if (!environment) return null
  return `${environment.baseUrl.replace(/\/+$/, "")}/${pathOrUrl.replace(/^\/+/, "")}`
}
