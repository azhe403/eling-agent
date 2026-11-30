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

export type ApikerRequest = {
  id: string
  moduleId: string
  name: string
  source: string
}

export type ApikerEnvironment = {
  id: string
  moduleId: string
  name: string
  baseUrl: string
  isDefault: boolean
}

export type ApikerScratchEntry = { id: string; name: string }

export type ApikerRunResult = {
  ok: boolean
  statusCode: number
  body: string | null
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
  moduleDetail: (id: string) =>
    apiFetch<{ requests: ApikerRequest[]; environments: ApikerEnvironment[] }>(
      `/api/apiker/modules/${encodeURIComponent(id)}`),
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
  run: (requestId: string, body: string, query: Record<string, string>) =>
    apiFetch<ApikerRunResult>("/api/apiker/run", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ requestId, body: body || null, query }),
    }),
}
