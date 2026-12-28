/** Types and pure rules of the AI Providers section, mirroring /api/agent/provider. */

export type ProviderKind = "api" | "claude-code"

/** One stored provider. The key is never sent back: only whether one is stored. */
export interface ProviderProfile {
  id: string
  name: string
  kind: ProviderKind
  enabled: boolean
  baseUrl: string | null
  model: string | null
  hasKey: boolean
  programPath: string | null
  modelsCached: string[]
  isDefault: boolean
  contextSizes?: Record<string, number> | null
  manualContextSizes?: Record<string, number> | null
  estimatedContextSizes?: Record<string, number> | null
  hiddenModels?: string[] | null
  modelLabels?: Record<string, string> | null
}

export interface ModelList {
  models: string[]
  contextSizes?: Record<string, number> | null
  estimatedContextSizes?: Record<string, number> | null
  modelLabels?: Record<string, string> | null
}

export interface ProviderStatus {
  state: string
  message: string
  version?: string | null
  path?: string | null
}

export interface ProviderTest {
  ok: boolean
  message: string
}

export interface ClaudeInstall {
  state: string
  message?: string | null
  output?: string | null
}

/** Fields to change. A missing field keeps the stored value; an empty string clears it. */
export interface ProviderChange {
  name?: string
  baseUrl?: string
  model?: string
  /** Empty means "keep the stored key", so it is left out before sending. */
  apiKey?: string
  programPath?: string
  enabled?: boolean
  manualContextSizes?: Record<string, number>
  hiddenModels?: string[]
}

export interface ProviderCreate extends ProviderChange {
  kind: ProviderKind
}

export type Message = { type: "success" | "error"; text: string }

/** The smallest and largest context size the backend accepts, in tokens. */
export const MIN_TOKENS = 1_000
export const MAX_TOKENS = 100_000_000

export const KIND_LABEL: Record<ProviderKind, string> = {
  api: "API",
  "claude-code": "Claude Code",
}

/** Scheme and host with port, the way the backend compares addresses; null for a text that is no web address. */
export function serverOf(url: string | null | undefined): string | null {
  const text = url?.trim() ?? ""
  if (text === "") return null
  try {
    const parsed = new URL(text)
    if (parsed.protocol !== "http:" && parsed.protocol !== "https:") return null
    return `${parsed.protocol}//${parsed.host}`
  } catch {
    return null
  }
}

/** A stored key is dropped when saving this address, because it belongs to another server. */
export function keyWouldBeDropped(profile: ProviderProfile, baseUrl: string): boolean {
  return profile.kind === "api" && profile.hasKey && serverOf(baseUrl) !== serverOf(profile.baseUrl)
}

/** "200k", "1.5M" or "131072" as tokens, or null when it is not a size the backend accepts. */
export function parseTokens(text: string): number | null {
  const match = /^(\d+(?:\.\d+)?)\s*([kKmM]?)$/.exec(text.trim().replace(/,/g, ""))
  if (!match) return null
  const unit = match[2].toLowerCase()
  const scale = unit === "m" ? 1_000_000 : unit === "k" ? 1_000 : 1
  const tokens = Math.round(Number(match[1]) * scale)
  return tokens >= MIN_TOKENS && tokens <= MAX_TOKENS ? tokens : null
}

const oneDecimal = (value: number): string => String(Math.round(value * 10) / 10)

export function formatTokens(tokens: number): string {
  if (tokens >= 1_000_000) return `${oneDecimal(tokens / 1_000_000)}M`
  if (tokens >= 1_000) return `${oneDecimal(tokens / 1_000)}k`
  return String(tokens)
}

/** The model names a provider knows: listed, chosen, or given a size by hand. */
export function modelNames(profile: ProviderProfile): string[] {
  const names = new Set<string>([
    ...profile.modelsCached,
    ...(profile.model ? [profile.model] : []),
    ...Object.keys(profile.manualContextSizes ?? {}),
  ])
  return [...names].filter((name) => name.length > 0).sort((a, b) => a.localeCompare(b))
}

export interface ModelSize {
  tokens: number
  source: "entered" | "known" | "estimate"
}

/** A size entered by hand comes first, then a known size, then a public estimate. */
export function sizeOf(profile: ProviderProfile, model: string): ModelSize | null {
  const entered = profile.manualContextSizes?.[model]
  if (entered !== undefined) return { tokens: entered, source: "entered" }
  const known = profile.contextSizes?.[model]
  if (known !== undefined) return { tokens: known, source: "known" }
  const estimate = profile.estimatedContextSizes?.[model]
  if (estimate !== undefined) return { tokens: estimate, source: "estimate" }
  return null
}

export function sizeText(size: ModelSize | null, kind: ProviderKind): string {
  if (size === null) return kind === "api" ? "Unknown" : ""
  return size.source === "estimate" ? `~${formatTokens(size.tokens)}` : formatTokens(size.tokens)
}

export function summaryOf(profile: ProviderProfile): string {
  const model = profile.model ? profile.model : profile.kind === "claude-code" ? "Default model" : "No model chosen"
  return `${KIND_LABEL[profile.kind]} · ${model}`
}

/** The command the user runs in their own terminal; Eling never runs or sees the sign-in. */
export function claudeSignInCommand(programPath: string | null | undefined): string {
  return programPath ? `"${programPath}" auth login` : "claude auth login"
}

export function statusLabel(profile: ProviderProfile, status: ProviderStatus | null, failed: boolean, checking: boolean): string {
  if (!profile.enabled) return "Off"
  if (checking) return "Checking…"
  if (failed) return "Status unavailable"
  const isClaude = profile.kind === "claude-code"
  switch (status?.state) {
    case "ok":
      return isClaude ? "Signed in" : "Set up"
    case "not_configured":
      return isClaude ? "Not set up" : "Base URL missing"
    case "not_installed":
      return "Not installed"
    case "not_signed_in":
      return "Not signed in"
    case "error":
      return "Check failed"
    default:
      return "Status unknown"
  }
}

/** The help under a status that is not fine. A failed check says why in its own words. */
export function statusHelp(profile: ProviderProfile, status: ProviderStatus | null): string {
  if (!profile.enabled || status === null) return ""
  switch (status.state) {
    case "not_signed_in":
      return "Run this command in your own terminal on the machine this instance runs on and sign in there, then check again. Eling never asks for your Claude sign-in."
    case "not_installed":
      return profile.programPath
        ? `No usable claude program at ${profile.programPath}. Correct the program path, or clear it to find claude automatically.`
        : "Claude Code was not found on the machine this instance runs on. If it is there, set its program path here."
    case "not_configured":
    case "error":
      return status.message
    default:
      return ""
  }
}
