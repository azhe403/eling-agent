import type { ApikerEnvironment, ApikerModule } from "./apiker-client"

export type EffectiveEnvironment = {
  environment: ApikerEnvironment
  /** The module that owns it: the module itself or one of its ancestors. */
  ownerId: string
}

/** The default a run uses: the module's own, otherwise the nearest ancestor's. */
export function effectiveEnvironment(
  moduleId: string,
  moduleById: Record<string, ApikerModule | undefined>,
  environmentsByModule: Record<string, ApikerEnvironment[]>,
): EffectiveEnvironment | null {
  const seen = new Set<string>()
  let id: string | null = moduleId
  while (id !== null && !seen.has(id)) {
    seen.add(id)
    const environment = environmentsByModule[id]?.find((e) => e.isDefault)
    if (environment) return { environment, ownerId: id }
    id = moduleById[id]?.parentId ?? null
  }
  return null
}

const ABSOLUTE = /^https?:\/\//i

/** Mirrors the server's join; null when there is no base URL to complete the path. */
export function requestUrl(pathOrUrl: string, environment: ApikerEnvironment | undefined): string | null {
  if (ABSOLUTE.test(pathOrUrl)) return pathOrUrl
  if (!environment) return null
  return `${environment.baseUrl.replace(/\/+$/, "")}/${pathOrUrl.replace(/^\/+/, "")}`
}
