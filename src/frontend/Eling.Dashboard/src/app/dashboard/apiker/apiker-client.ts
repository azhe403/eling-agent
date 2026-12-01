import { apiFetch } from "@/lib/api"

export type ApikerModule = {
  id: string
  name: string
  parentId: string | null
  description: string | null
}

export type ApikerNode = {
  id: string
  name: string
  parentId: string | null
  children: ApikerNode[]
}

export type ApikerStep = { method: string; pathOrUrl: string; body: string | null }

export type ApikerRequest = {
  id: string
  moduleId: string
  name: string
  source: string
  steps: ApikerStep[]
  /** "/"-separated folder path taken from the spec, if any. */
  folder: string | null
}

export type ApikerEnvironment = {
  id: string
  moduleId: string
  name: string
  baseUrl: string
  headers: ApikerHeader[]
  isDefault: boolean
  createdAt: string
  updatedAt: string
}

export type ApikerHeader = { name: string; value: string }

export type ApikerSpecSource = {
  id: string
  moduleId: string
  kind: "url" | "file"
  url: string | null
  originalFileName: string | null
  title: string | null
  version: string | null
  operationCount: number
  scheduleEnabled: boolean
  intervalMinutes: number | null
  nextRunAt: string | null
  lastRunAt: string | null
  lastStatus: string | null
  lastError: string | null
}

export type ApikerScratchEntry = { id: string; name: string; steps: ApikerStep[] }

export type ApikerRunResult = {
  ok: boolean
  statusCode: number
  reasonPhrase: string
  headers: Record<string, string>
  body: string | null
  isBinary: boolean
  bodyTruncated: boolean
  timedOut: boolean
  durationMs: number
  error: string | null
}

export const apikerApi = {
  tree: () => apiFetch<ApikerNode[]>("/api/apiker/tree"),
  createModule: (name: string, parentId: string | null) =>
    apiFetch<ApikerModule>("/api/apiker/modules", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, parentId }),
    }),
  updateModule: (id: string, name: string, parentId: string | null, description: string | null) =>
    apiFetch<ApikerModule>(`/api/apiker/modules/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, parentId, description }),
    }),
  moduleDetail: (id: string) =>
    apiFetch<{
      module: ApikerModule
      requests: ApikerRequest[]
      environments: ApikerEnvironment[]
      specSource: ApikerSpecSource | null
    }>(`/api/apiker/modules/${encodeURIComponent(id)}`),
  /** Replaces the module's whole environment set. */
  saveEnvironments: (moduleId: string, environments: ApikerEnvironment[]) =>
    apiFetch<ApikerEnvironment[]>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/environments`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ environments }),
    }),
  reimport: (specId: string) =>
    apiFetch<ApikerSpecSource>(
      `/api/apiker/spec-sources/${encodeURIComponent(specId)}/refresh`, { method: "POST" }),
  setSchedule: (specId: string, enabled: boolean, intervalMinutes: number) =>
    apiFetch<ApikerSpecSource>(`/api/apiker/spec-sources/${encodeURIComponent(specId)}/schedule`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ enabled, intervalMinutes }),
    }),
  importOpenApi: (moduleId: string, name: string, url: string, file: File | null) => {
    const form = new FormData()
    form.set("name", name)
    if (file) form.set("file", file)
    else form.set("url", url)
    return apiFetch<{ id: string; operationCount: number }>(
      `/api/apiker/modules/${encodeURIComponent(moduleId)}/import/openapi`,
      { method: "POST", body: form })
  },
  scratchpad: () =>
    apiFetch<ApikerScratchEntry[]>("/api/apiker/scratchpad"),
  importCurl: (name: string, command: string) =>
    apiFetch<ApikerScratchEntry>("/api/apiker/scratchpad", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, command }),
    }),
  run: (
    requestId: string,
    values: { body: string | null; query: Record<string, string>; variables: Record<string, string> },
    env: string | null,
  ) =>
    apiFetch<ApikerRunResult>("/api/apiker/run", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ requestId, ...values, env }),
    }),
}
