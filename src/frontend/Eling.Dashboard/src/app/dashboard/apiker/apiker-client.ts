import { apiFetch } from "@/lib/api"

export type ApikerModule = {
  id: string
  name: string
  parentId: string | null
  description: string | null
  updatedAt: string
  /** Sent with every request of this module and of the modules inside it. */
  headers?: ApikerHeader[] | null
}

export type ApikerNode = {
  id: string
  name: string
  parentId: string | null
  /** The module's own description, shown beside its name; null when none. */
  description?: string | null
  children: ApikerNode[]
}

export type ApikerBodyType = "json" | "text" | "urlencoded" | "multipart"

export type ApikerFormField = {
  name: string
  value: string
  /** A disabled row is kept but not sent. */
  enabled?: boolean
  /** Multipart only: value is a file path sent as the part. */
  isFile?: boolean
}

export type ApikerStep = {
  method: string
  pathOrUrl: string
  body: string | null
  /** Null is old data: the body text is sent as JSON when it parses, else as text. */
  bodyType?: ApikerBodyType | null
  formFields?: ApikerFormField[] | null
}

export type ApikerRequest = {
  id: string
  moduleId: string
  name: string
  source: string
  steps: ApikerStep[]
  /** The spec source this generated request came from, if any. */
  specSourceId?: string | null
  /** "/"-separated folder path taken from the spec, if any. */
  folder: string | null
}

/** Outcome of a reimport: the updated source, and how many requests removal dropped. */
export type ApikerReimportOutcome = {
  spec: ApikerSpecSource | null
  error: string | null
  removed: number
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
  /** Only GET, HEAD and OPTIONS may run on this environment. Always sent by the server; absent reads as false. */
  blocksMutations?: boolean
}

export type ApikerEnvironmentMatch = {
  name: string
  /** How the name matches; absent means exact. */
  mode?: "exact" | "contains" | "startsWith" | "endsWith"
  /** The older form of the contains mode. */
  contains?: boolean
}

export type ApikerHeader = {
  name: string
  value: string
  /** A disabled header is kept but not sent. */
  enabled?: boolean
  /** Apply only in these environments; empty means everywhere. */
  onlyInEnvironments?: ApikerEnvironmentMatch[] | null
  /** Never apply in these environments; wins over onlyInEnvironments. */
  exceptInEnvironments?: ApikerEnvironmentMatch[] | null
}

export type ApikerHeaderResolution = {
  environment: string | null
  applied: Array<{ owner: string; header: ApikerHeader }>
  skipped: Array<{ owner: string; header: ApikerHeader; reason: string }>
}

export type ApikerSpecSource = {
  id: string
  moduleId: string
  kind: "url" | "file"
  url: string | null
  originalFileName: string | null
  title: string | null
  version: string | null
  /** A user-chosen name that replaces the generated one; null keeps it. */
  nameOverride: string | null
  operationCount: number
  /** Position in the module's fallback chain; lower is tried first. */
  sortOrder: number
  scheduleEnabled: boolean
  intervalMinutes: number | null
  nextRunAt: string | null
  lastRunAt: string | null
  lastStatus: string | null
  lastError: string | null
}

/** An agent request waiting for a person's decision. */
export type ApikerApproval = {
  id: string
  moduleId: string
  method: string
  url: string
  body: string | null
  requestName: string
  reason: string
  createdAt: string
}

/** A module whose agent requests, other than deletes, pass without asking until then. */
export type ApikerAutoAllow = {
  moduleId: string
  expiresAt: string
  /** The method the window covers; absent/null on legacy windows (all but DELETE). */
  method?: string | null
}

export type ApikerScratchEntry = { id: string; name: string; steps: ApikerStep[]; folder?: string | null }

/** "keep" shows the stored path as typed; "fields" shows its query as rows. */
export type ApikerQueryInPath = "keep" | "fields"

export type ApikerHostRule = { host: string; enabled: boolean; createdAt: string; updatedAt: string | null }

/** The user-scope HTTP settings; the server replaces all of them on save. */
export type ApikerConfig = {
  defaultTimeoutSeconds: number
  maxResponseBodyBytes: number
  maxRedirects: number
  restrictToAllowedHosts: boolean
  allowedHosts: ApikerHostRule[]
  blockedHosts: ApikerHostRule[]
  updatedAt: string
  /** Absent on an old server reads as "keep". */
  queryInPath?: ApikerQueryInPath
}

/** One query pair of a path. A null value is a bare name with no "=". */
export type ApikerPathParam = { name: string; value: string | null; isPlaceholder: boolean }

/** A stored path shaped for the page; nothing is stored by asking for it. */
export type ApikerPathView = { pathOrUrl: string; path: string; params: ApikerPathParam[] }

/** Either the full text, or a path with its rows. */
export type ApikerPathViewRequest = { pathOrUrl?: string; path?: string; params?: ApikerPathParam[] }

/** The shared expand/collapse position of the Apiker tree; see tree-state.ts. */
export type ApikerTreeState = {
  collapsedModules: string[]
  openFolders: string[]
  openScratchFolders: string[]
  scratchCollapsed: boolean
}

export type ApikerTreeSection = "collapsedModules" | "openFolders" | "openScratchFolders" | "scratchCollapsed"

/** One node. open true means the node is expanded; key is ignored for scratchCollapsed. */
export type ApikerTreeStateChange = { section: ApikerTreeSection; key?: string; open: boolean }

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
  /** Base64 of the raw bytes when isBinary; absent for text responses. */
  bodyBase64?: string | null
}

export const apikerApi = {
  /** Modules are always listed A-Z by name, at every level. */
  tree: () => apiFetch<ApikerNode[]>("/api/apiker/tree"),
  createModule: (name: string, parentId: string | null) =>
    apiFetch<ApikerModule>("/api/apiker/modules", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, parentId }),
    }),
  /** Headers left out stay as they are; an empty list clears them. */
  updateModule: (
    id: string,
    name: string,
    parentId: string | null,
    description: string | null,
    headers?: ApikerHeader[],
  ) =>
    apiFetch<ApikerModule>(`/api/apiker/modules/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, parentId, description, headers }),
    }),
  /** The remembered per-tab inputs, as the JSON text the page serialized. */
  inputs: () => apiFetch<{ inputs: string }>("/api/apiker/inputs"),
  /** keepalive lets the write outlive the page that started it (leave-flush). */
  saveInputs: (inputs: string, keepalive = false) =>
    apiFetch<{ inputs: string }>("/api/apiker/inputs", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ inputs }),
      keepalive,
    }),
  /** Removes the module, its descendants and all they own. */
  deleteModule: (id: string) =>
    apiFetch<{ deleted: number }>(`/api/apiker/modules/${encodeURIComponent(id)}`, { method: "DELETE" }),
  deleteRequest: (id: string) =>
    apiFetch<{ deleted: string }>(`/api/apiker/requests/${encodeURIComponent(id)}`, { method: "DELETE" }),
  deleteScratchEntry: (id: string) =>
    apiFetch<{ deleted: string }>(`/api/apiker/scratchpad/${encodeURIComponent(id)}`, { method: "DELETE" }),
  /** Replaces the stored path (and optionally the method); refused server-side for URL-sourced spec items. */
  updateRequestPath: (id: string, pathOrUrl: string, method?: string) =>
    apiFetch<ApikerRequest>(`/api/apiker/requests/${encodeURIComponent(id)}/path`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ pathOrUrl, method }),
    }),
  /** Renames a request; the server trims it and suffixes a name taken in the module. */
  renameRequest: (id: string, name: string) =>
    apiFetch<ApikerRequest>(`/api/apiker/requests/${encodeURIComponent(id)}/name`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }),
  /** Turns a spec request into a manual one: the source no longer updates it. */
  detachRequest: (id: string) =>
    apiFetch<ApikerRequest>(`/api/apiker/requests/${encodeURIComponent(id)}/detach`, { method: "POST" }),
  /** Puts the source's last imported definition back on this request. */
  revertRequest: (id: string) =>
    apiFetch<ApikerRequest>(`/api/apiker/requests/${encodeURIComponent(id)}/revert`, { method: "POST" }),
  updateScratchPath: (id: string, pathOrUrl: string, method?: string) =>
    apiFetch<ApikerScratchEntry>(`/api/apiker/scratchpad/${encodeURIComponent(id)}/path`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ pathOrUrl, method }),
    }),
  moduleDetail: (id: string) =>
    apiFetch<{
      module: ApikerModule
      requests: ApikerRequest[]
      environments: ApikerEnvironment[]
      specSources: ApikerSpecSource[]
      specSource: ApikerSpecSource | null
    }>(`/api/apiker/modules/${encodeURIComponent(id)}`),
  /** Replaces the module's whole environment set. */
  saveEnvironments: (moduleId: string, environments: ApikerEnvironment[]) =>
    apiFetch<ApikerEnvironment[]>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/environments`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ environments }),
    }),
  reimport: (specId: string, removeMissing = false) =>
    apiFetch<ApikerReimportOutcome>(
      `/api/apiker/spec-sources/${encodeURIComponent(specId)}/refresh${removeMissing ? "?removeMissing=true" : ""}`,
      { method: "POST" }),
  /** Tries the module's sources top-down and returns the outcome plus every source. */
  resolveSources: (moduleId: string, removeMissing = false) =>
    apiFetch<{ used: string | null; error: string | null; removed: number; sources: ApikerSpecSource[] }>(
      `/api/apiker/modules/${encodeURIComponent(moduleId)}/spec-sources/resolve${removeMissing ? "?removeMissing=true" : ""}`,
      { method: "POST" }),
  /** Which headers a chosen environment applies and skips, decided by the backend. */
  headerResolution: (moduleId: string, env: string | null) =>
    apiFetch<ApikerHeaderResolution>(
      `/api/apiker/modules/${encodeURIComponent(moduleId)}/headers${env ? `?env=${encodeURIComponent(env)}` : ""}`),
  /** Corrects a URL source in place; requests change only on the next resolve. */
  updateSourceUrl: (specId: string, url: string) =>
    apiFetch<ApikerSpecSource>(`/api/apiker/spec-sources/${encodeURIComponent(specId)}/url`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ url }),
    }),
  reorderSources: (moduleId: string, ids: string[]) =>
    apiFetch<ApikerSpecSource[]>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/spec-sources/order`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ids }),
    }),
  deleteSource: (specId: string) =>
    apiFetch<{ deleted: string }>(`/api/apiker/spec-sources/${encodeURIComponent(specId)}`, { method: "DELETE" }),
  /** Replaces one source's document from an uploaded file; its id, order and name stay. */
  reimportSourceFile: (specId: string, file: File, removeMissing = false) => {
    const form = new FormData()
    form.set("file", file)
    if (removeMissing) form.set("removeMissing", "true")
    return apiFetch<ApikerReimportOutcome>(`/api/apiker/spec-sources/${encodeURIComponent(specId)}/file`, {
      method: "PUT",
      body: form,
    })
  },
  /** Adds a hand-written request to a module or one of its folders; never part of a spec. */
  createManualRequest: (moduleId: string, method: string, pathOrUrl: string, name: string | null, folder: string | null) =>
    apiFetch<ApikerRequest>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/requests`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ method, pathOrUrl, name, folder }),
    }),
  /** Sets a custom source name; null or blank clears it back to the generated one. */
  updateSourceName: (specId: string, name: string | null) =>
    apiFetch<ApikerSpecSource>(`/api/apiker/spec-sources/${encodeURIComponent(specId)}/name`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }),
  /** The one reimport schedule of a module's URL sources. */
  moduleSchedule: (moduleId: string) =>
    apiFetch<{ enabled: boolean; intervalMinutes: number }>(
      `/api/apiker/modules/${encodeURIComponent(moduleId)}/schedule`),
  /** Applies one schedule to every URL source of the module. */
  setModuleSchedule: (moduleId: string, enabled: boolean, intervalMinutes: number) =>
    apiFetch<ApikerSpecSource[]>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/schedule`, {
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
  scratchFolders: () => apiFetch<string[]>("/api/apiker/scratchpad/folders"),
  createScratchFolder: (folder: string) =>
    apiFetch<string[]>("/api/apiker/scratchpad/folders", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ folder }),
    }),
  /** A null folder moves the entry back to the Scratchpad root. */
  moveScratchEntry: (id: string, folder: string | null) =>
    apiFetch<{ id: string; folder: string | null }>(`/api/apiker/scratchpad/${encodeURIComponent(id)}/folder`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ folder }),
    }),
  /** Saves a parsed curl into a module (or one of its folders) as a manual request. */
  importCurlToModule: (moduleId: string, name: string, command: string, folder: string | null = null) =>
    apiFetch<ApikerRequest>(`/api/apiker/modules/${encodeURIComponent(moduleId)}/requests/curl`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, command, folder }),
    }),
  importCurl: (name: string, command: string) =>
    apiFetch<ApikerScratchEntry>("/api/apiker/scratchpad", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name, command }),
    }),
  treeState: () => apiFetch<ApikerTreeState>("/api/apiker/tree-state"),
  /** Changes one node of the shared tree position; the page applies it first and saves after. */
  setTreeNode: (change: ApikerTreeStateChange) =>
    apiFetch<ApikerTreeState>("/api/apiker/tree-state", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(change),
    }),
  config: () => apiFetch<ApikerConfig>("/api/apiker/config"),
  /** Saves the setting by replacing the whole config with the current one plus the new value. */
  saveQueryInPath: async (queryInPath: ApikerQueryInPath) => {
    const current = await apikerApi.config()
    return apiFetch<ApikerConfig>("/api/apiker/config", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ...current, queryInPath }),
    })
  },
  /** Shapes a stored path under the setting; stores nothing. */
  pathView: (req: ApikerPathViewRequest) =>
    apiFetch<ApikerPathView>("/api/apiker/path-view", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(req),
    }),
  approvals: () => apiFetch<ApikerApproval[]>("/api/apiker/approvals"),
  autoAllow: () => apiFetch<ApikerAutoAllow[]>("/api/apiker/auto-allow"),
  revokeAutoAllow: (moduleId: string, method?: string | null) =>
    apiFetch<unknown>(
      `/api/apiker/auto-allow/${encodeURIComponent(moduleId)}${method ? `?method=${encodeURIComponent(method)}` : ""}`,
      { method: "DELETE" }),
  /** allowMinutes also lets the same module's later non-delete requests through for that long. */
  decide: (id: string, approve: boolean, allowMinutes?: number) =>
    apiFetch<unknown>(
      `/api/apiker/approvals/${encodeURIComponent(id)}/${approve ? "approve" : "deny"}${allowMinutes ? `?allowMinutes=${allowMinutes}` : ""}`,
      { method: "POST" },
    ),
  run: (
    requestId: string,
    values: {
      body: string | null
      bodyType?: ApikerBodyType | null
      formFields?: ApikerFormField[] | null
      query: Record<string, string>
      variables: Record<string, string>
    },
    env: string | null,
  ) =>
    apiFetch<ApikerRunResult>("/api/apiker/run", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ requestId, ...values, env }),
    }),
  /** The same resolution a run performs, as a curl command with secrets masked. */
  curlPreview: (
    requestId: string,
    values: {
      body: string | null
      bodyType?: ApikerBodyType | null
      formFields?: ApikerFormField[] | null
      query: Record<string, string>
      variables: Record<string, string>
    },
    env: string | null,
  ) =>
    apiFetch<{ curl: string }>("/api/apiker/run/curl", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ requestId, ...values, env }),
    }),
}

export type ApikerPreset = { id: string; requestId: string; name: string; inputs: string; createdAt: string; updatedAt: string }

export const presetsApi = {
  all: () => apiFetch<ApikerPreset[]>("/api/apiker/presets"),
  list: (requestId: string) =>
    apiFetch<ApikerPreset[]>(`/api/apiker/presets?requestId=${encodeURIComponent(requestId)}`),
  save: (requestId: string, name: string, inputs: string) =>
    apiFetch<ApikerPreset[]>("/api/apiker/presets", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ requestId, name, inputs }),
    }),
  rename: (id: string, name: string) =>
    apiFetch<ApikerPreset>(`/api/apiker/presets/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }),
  remove: (id: string) =>
    apiFetch<unknown>(`/api/apiker/presets/${encodeURIComponent(id)}`, { method: "DELETE" }),
  /** Copies the whole saved input set; a blank name gets the server's unique "(copy)" name. */
  duplicate: (id: string, name: string | null) =>
    apiFetch<ApikerPreset>(`/api/apiker/presets/${encodeURIComponent(id)}/duplicate`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name }),
    }),
  /** Autosaves the inputs of an open preset; the name is untouched. A version makes a stale write a 409. */
  saveInputs: (id: string, inputs: string, expectedUpdatedAt?: string) =>
    apiFetch<ApikerPreset>(`/api/apiker/presets/${encodeURIComponent(id)}`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ inputs, expectedUpdatedAt }),
    }),
}

export const duplicateApi = {
  scratchEntry: (id: string) =>
    apiFetch<ApikerScratchEntry>(`/api/apiker/scratchpad/${encodeURIComponent(id)}/duplicate`, { method: "POST" }),
  moduleRequest: (id: string) =>
    apiFetch<ApikerRequest>(`/api/apiker/requests/${encodeURIComponent(id)}/duplicate`, { method: "POST" }),
}