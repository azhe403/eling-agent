import type { ApikerSpecSource } from "./apiker-client"

/** The generated name: Title | Version, then the URL, file name or id. */
export function generatedSourceName(spec: ApikerSpecSource): string {
  if (!spec.title) return spec.url ?? spec.originalFileName ?? spec.id
  return spec.version ? `${spec.title} | ${spec.version}` : spec.title
}

/** The name a source shows: a custom override, else the generated one. */
export function effectiveSourceName(spec: ApikerSpecSource): string {
  return spec.nameOverride?.trim() || generatedSourceName(spec)
}
