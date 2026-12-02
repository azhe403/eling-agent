/** Sort direction for the module list. Server-side, read-only; stored data is never changed. */
export type ModuleOrder = "asc" | "desc"

export const DEFAULT_MODULE_ORDER: ModuleOrder = "asc"

export const MODULE_ORDERS = ["asc", "desc"] as const

/** Only "desc" mirrors; anything else is natural order. */
export const parseModuleOrder = (value: string | null | undefined): ModuleOrder =>
  value?.toLowerCase() === "desc" ? "desc" : "asc"
