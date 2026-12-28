import { apiFetch } from "@/lib/api"

import type {
  ClaudeInstall,
  ModelList,
  ProviderChange,
  ProviderCreate,
  ProviderProfile,
  ProviderStatus,
  ProviderTest,
} from "./providers-model"

const ROOT = "/api/agent/provider"

const json = (method: string, body: unknown): RequestInit => ({
  method,
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
})

const profileUrl = (id: string) => `${ROOT}/profiles/${encodeURIComponent(id)}`

export const listProviders = () => apiFetch<ProviderProfile[]>(`${ROOT}/profiles`)

export const createProvider = (body: ProviderCreate) =>
  apiFetch<ProviderProfile>(`${ROOT}/profiles`, json("POST", body))

export const updateProvider = (id: string, body: ProviderChange) =>
  apiFetch<ProviderProfile>(profileUrl(id), json("PUT", body))

export const deleteProvider = (id: string) => apiFetch<void>(profileUrl(id), { method: "DELETE" })

export const reorderProviders = (ids: string[]) =>
  apiFetch<ProviderProfile[]>(`${ROOT}/profiles/order`, json("PUT", { ids }))

export const fetchProviderModels = (id: string) =>
  apiFetch<ModelList>(`${profileUrl(id)}/models`, json("POST", {}))

/** Tests the values given, which are used without being saved; a blank key uses the stored one for the same server. */
export const testProvider = (id: string, body: ProviderChange) =>
  apiFetch<ProviderTest>(`${profileUrl(id)}/test`, json("POST", body))

export const providerStatus = (id: string) => apiFetch<ProviderStatus>(`${profileUrl(id)}/status`)

export const readClaudeInstall = () => apiFetch<ClaudeInstall>(`${ROOT}/claude-code/install`)

export const startClaudeInstall = () => apiFetch<ClaudeInstall>(`${ROOT}/claude-code/install`, json("POST", {}))
