"use client"

import { useCallback, useEffect, useRef, useState } from "react"
import Link from "next/link"
import { DashboardHeader } from "@/components/dashboard-header"
import {
  AlertCircle,
  CheckCircle2,
  HelpCircle,
  Loader2,
  PlugZap,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
} from "lucide-react"
import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Switch } from "@/components/ui/switch"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { apiFetch } from "@/lib/api"
import {
  fetchProviderModels,
  listProviders,
} from "@/app/dashboard/settings/providers-api"
import type { ProviderProfile } from "@/app/dashboard/settings/providers-model"

interface JudgeView {
  enabled: boolean
  providerId: string | null
  providerName: string | null
  providerKind: string | null
  model: string | null
  timeoutSeconds: number
  isConfigured: boolean
  problem: string | null
}

interface TestResponse {
  ok: boolean
  message: string
}

export function Judge() {
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [testing, setTesting] = useState(false)
  const [fetchingModels, setFetchingModels] = useState(false)

  const [enabled, setEnabled] = useState(false)
  const [providerId, setProviderId] = useState("")
  const [model, setModel] = useState("")
  const [timeoutSeconds, setTimeoutSeconds] = useState("10")
  const [problem, setProblem] = useState<string | null>(null)
  const [isConfigured, setIsConfigured] = useState(false)

  const [providers, setProviders] = useState<ProviderProfile[]>([])
  const [availableModels, setAvailableModels] = useState<string[]>([])
  const [message, setMessage] = useState<{ type: "success" | "error"; text: string } | null>(null)
  const [testResult, setTestResult] = useState<TestResponse | null>(null)

  const applyView = useCallback((view: JudgeView) => {
    setEnabled(view.enabled)
    setProviderId(view.providerId ?? "")
    setModel(view.model ?? "")
    setTimeoutSeconds(String(view.timeoutSeconds))
    setProblem(view.problem)
    setIsConfigured(view.isConfigured)
  }, [])

  const loadModels = useCallback(async (id: string, currentModel: string, showFeedback = false) => {
    if (!id) return
    setFetchingModels(true)
    if (showFeedback) setMessage(null)
    try {
      const data = await fetchProviderModels(id)
      const list = data?.models ?? []
      setAvailableModels(list)
      if (list.length > 0 && (!currentModel || !list.includes(currentModel))) {
        setModel(list[0])
      }
      if (showFeedback) {
        setMessage({ type: "success", text: `Retrieved ${list.length} model(s) from the AI provider.` })
      }
    } catch (err) {
      setAvailableModels([])
      if (showFeedback) {
        setMessage({
          type: "error",
          text: err instanceof Error ? err.message : "Failed to fetch models from the AI provider.",
        })
      }
    } finally {
      setFetchingModels(false)
    }
  }, [])

  // False until the stored configuration is in the form.
  const loaded = useRef(false)

  // Callers set loading first; this function sets state only after its first await.
  const reload = useCallback(async () => {
    try {
      const [view, list] = await Promise.all([
        apiFetch<JudgeView | undefined>("/api/judge/config", { cache: "no-store" }),
        listProviders(),
      ])
      loaded.current = true
      setProviders(list ?? [])
      if (view) {
        applyView(view)
        if (view.providerId) await loadModels(view.providerId, view.model ?? "")
      }
    } catch (err) {
      setMessage({
        type: "error",
        text: err instanceof Error ? err.message : "Failed to load judge configuration.",
      })
    } finally {
      setLoading(false)
    }
  }, [applyView, loadModels])

  // The first load: every state update comes after an await, so nothing renders synchronously.
  useEffect(() => {
    let ignore = false
    async function loadInitial() {
      try {
        const [view, list] = await Promise.all([
          apiFetch<JudgeView | undefined>("/api/judge/config", { cache: "no-store" }),
          listProviders(),
        ])
        if (ignore) return
        loaded.current = true
        setProviders(list ?? [])
        if (view) {
          applyView(view)
          if (view.providerId) await loadModels(view.providerId, view.model ?? "")
        }
      } catch (err) {
        if (!ignore) {
          setMessage({
            type: "error",
            text: err instanceof Error ? err.message : "Failed to load judge configuration.",
          })
        }
      } finally {
        if (!ignore) setLoading(false)
      }
    }
    void loadInitial()
    return () => {
      ignore = true
    }
  }, [applyView, loadModels])

  // Only a form that never loaded: a reload would overwrite what is being typed.
  useBackendRecovery(() => {
    if (loaded.current) return
    setMessage(null)
    setLoading(true)
    void reload()
  })

  const handleProviderChange = (id: string) => {
    setProviderId(id)
    setModel("")
    setAvailableModels([])
    setTestResult(null)
    void loadModels(id, "")
  }

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault()
    setMessage(null)
    setSaving(true)

    try {
      const seconds = Number(timeoutSeconds)
      const updated = await apiFetch<JudgeView | undefined>("/api/judge/config", {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          enabled,
          providerId,
          model: model.trim(),
          timeoutSeconds: seconds > 0 ? seconds : 10,
        }),
      })
      if (updated) applyView(updated)
      setMessage({ type: "success", text: "Semantic judge configuration saved successfully." })
    } catch (err) {
      setMessage({
        type: "error",
        text: err instanceof Error ? err.message : "Failed to save configuration.",
      })
    } finally {
      setSaving(false)
    }
  }

  const handleTest = async () => {
    setTesting(true)
    setTestResult(null)
    setMessage(null)

    try {
      const data = await apiFetch<TestResponse | undefined>("/api/judge/test", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ providerId, model: model.trim() }),
      })
      setTestResult(data ?? null)
    } catch (err) {
      setTestResult({
        ok: false,
        message: err instanceof Error ? err.message : "The judge test failed.",
      })
    } finally {
      setTesting(false)
    }
  }

  const handleFetchModels = async () => {
    await loadModels(providerId, model, true)
  }

  // The selected provider stays in the list even when it was removed, so the form does not blank out.
  const selectedProvider = providers.find((p) => p.id === providerId)
  const displayedModels =
    availableModels.length > 0
      ? model && !availableModels.includes(model)
        ? [...availableModels, model]
        : availableModels
      : model
        ? [model]
        : []

  return (
    <>
      <DashboardHeader label="Judge" />

      <div className="flex w-full flex-1 flex-col gap-4 p-4 pt-4">
        {/* Top Status Card */}
        <Card>
          <CardHeader className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
            <div className="flex flex-col gap-1">
              <CardTitle className="text-base">Memory Semantic Judge</CardTitle>
              <CardDescription>
                LLM-backed dedup & relationship evaluator for{" "}
                <code className="bg-muted rounded px-1 py-0.5 text-xs">memory_save</code>
              </CardDescription>
            </div>

            <div className="flex items-center gap-2">
              {loading ? (
                <div className="flex items-center gap-1.5 text-xs text-muted-foreground">
                  <Loader2 className="size-3.5 animate-spin" />
                  <span>Loading...</span>
                </div>
              ) : enabled && isConfigured ? (
                <span className="flex items-center gap-1.5 rounded-full border border-emerald-500/30 bg-emerald-500/10 px-2.5 py-1 text-[11px] font-medium text-emerald-600 dark:text-emerald-400">
                  <ShieldCheck className="size-3.5" />
                  Active & Configured
                </span>
              ) : enabled && !isConfigured ? (
                <span className="flex items-center gap-1.5 rounded-full border border-amber-500/30 bg-amber-500/10 px-2.5 py-1 text-[11px] font-medium text-amber-600 dark:text-amber-400">
                  <ShieldAlert className="size-3.5" />
                  Enabled (Incomplete)
                </span>
              ) : (
                <span className="flex items-center gap-1.5 rounded-full border border-border/50 bg-muted/30 px-2.5 py-1 text-[11px] font-medium text-muted-foreground">
                  Disabled (Heuristic Dedup)
                </span>
              )}

              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  setLoading(true)
                  void reload()
                }}
                disabled={loading}
                title="Reload configuration"
              >
                <RefreshCw className={`size-3.5 ${loading ? "animate-spin" : ""}`} />
              </Button>
            </div>
          </CardHeader>

          <CardContent>
            <div className="rounded-lg bg-muted/50 p-3 text-xs leading-relaxed text-muted-foreground">
              The semantic judge acts as an authoritative decider for incoming memories (determining if a memory is an exact revision, contradiction, superset, or unrelated). When disabled or unconfigured, Eling automatically and safely degrades to bag-of-words heuristic similarity.
            </div>
          </CardContent>
        </Card>

        {/* Notification alerts */}
        {message && (
          <div
            className={`flex items-start gap-2.5 rounded-lg border p-3 text-sm ${
              message.type === "success"
                ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-700 dark:text-emerald-300"
                : "border-destructive/50 bg-destructive/10 text-destructive"
            }`}
          >
            {message.type === "success" ? (
              <CheckCircle2 className="mt-0.5 size-4 shrink-0" />
            ) : (
              <AlertCircle className="mt-0.5 size-4 shrink-0" />
            )}
            <div className="flex-1">{message.text}</div>
          </div>
        )}

        {/* Configuration Form Card */}
        <form onSubmit={handleSave} autoComplete="off">
          <Card>
            <CardHeader className="border-b">
              <div className="flex items-center justify-between">
                <div className="flex flex-col gap-1">
                  <Label htmlFor="enabled" className="text-sm font-medium cursor-pointer">
                    Enable Semantic Judge
                  </Label>
                  <CardDescription className="text-xs">
                    Participates in dedup decisions during memory save operations.
                  </CardDescription>
                </div>
                <Switch
                  id="enabled"
                  checked={enabled}
                  onCheckedChange={(checked) => setEnabled(Boolean(checked))}
                />
              </div>
            </CardHeader>

            <CardContent className="flex flex-col gap-4">
              {/* AI Provider */}
              <div className="flex flex-col gap-2">
                <div className="flex items-center justify-between">
                  <Label htmlFor="provider" className="text-sm font-medium">
                    AI Provider
                  </Label>
                  <Link
                    href="/dashboard/settings?section=providers"
                    className="text-xs text-primary underline-offset-4 hover:underline"
                  >
                    Manage AI providers
                  </Link>
                </div>
                <Select
                  value={providerId}
                  onValueChange={(val) => {
                    if (val) handleProviderChange(val)
                  }}
                  disabled={loading || providers.length === 0}
                >
                  <SelectTrigger id="provider" className="w-full">
                    <SelectValue placeholder={providers.length === 0 ? "No AI providers saved" : "Select AI provider"}>
                      {selectedProvider
                        ? `${selectedProvider.name} (${selectedProvider.kind === "claude-code" ? "Claude Code" : "API"})`
                        : undefined}
                    </SelectValue>
                  </SelectTrigger>
                  <SelectContent>
                    {providers.map((p) => (
                      <SelectItem key={p.id} value={p.id}>
                        {p.name}
                        {p.enabled ? "" : " (disabled)"}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                <span className="text-xs text-muted-foreground">
                  The judge uses this saved provider, independent of the provider of the active chat.
                  {selectedProvider?.kind === "claude-code"
                    ? " Claude Code is started for saves only; recall summaries never use it."
                    : ""}
                </span>
              </div>

              {/* Model Selector Dropdown */}
              <div className="flex flex-col gap-2">
                <div className="flex items-center justify-between">
                  <Label htmlFor="model" className="text-sm font-medium">
                    Model
                  </Label>
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    className="h-7 text-xs gap-1.5 px-2"
                    onClick={handleFetchModels}
                    disabled={fetchingModels || !providerId}
                  >
                    {fetchingModels ? (
                      <Loader2 className="size-3 animate-spin" />
                    ) : (
                      <RefreshCw className="size-3" />
                    )}
                    Fetch Models
                  </Button>
                </div>

                <div className="w-full">
                  <Select
                    value={model}
                    onValueChange={(val) => {
                      if (val) setModel(val)
                    }}
                    disabled={fetchingModels || displayedModels.length === 0}
                  >
                    <SelectTrigger id="model" className="w-full">
                      <SelectValue placeholder={fetchingModels ? "Fetching models..." : "Select model"} />
                    </SelectTrigger>
                    <SelectContent>
                      {displayedModels.map((m) => (
                        <SelectItem key={m} value={m}>
                          {m}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </div>

                <span className="text-xs text-muted-foreground">
                  {displayedModels.length === 0
                    ? "Choose an AI provider, then its models load here."
                    : "Model the judge asks for semantic deduplication decisions."}
                </span>
              </div>

              {/* Timeout Seconds */}
              <div className="flex flex-col gap-2">
                <Label htmlFor="timeoutSeconds" className="text-sm font-medium flex items-center gap-1.5">
                  Timeout per judge call (seconds)
                  <span className="text-muted-foreground font-normal text-xs" title="Used for each judge call">
                    <HelpCircle className="size-3.5 inline" />
                  </span>
                </Label>
                <Input
                  id="timeoutSeconds"
                  type="number"
                  min="1"
                  max="120"
                  value={timeoutSeconds}
                  onChange={(e) => setTimeoutSeconds(e.target.value)}
                  className="max-w-[200px]"
                  autoComplete="off"
                />
                <span className="text-xs text-muted-foreground">
                  Default 10s for an API provider and 20s for Claude Code. A timed-out judge falls back to the heuristic.
                </span>
              </div>

              {/* Why the judge cannot run yet */}
              {problem && !isConfigured && (
                <div className="flex items-start gap-2.5 rounded-lg border border-amber-500/30 bg-amber-500/10 p-3 text-xs text-amber-700 dark:text-amber-300">
                  <ShieldAlert className="mt-0.5 size-4 shrink-0" />
                  <div className="flex-1">{problem}</div>
                </div>
              )}

              {/* Test result */}
              {testResult && (
                <div
                  className={`flex items-start gap-2.5 rounded-lg border p-3 text-xs ${
                    testResult.ok
                      ? "border-emerald-500/30 bg-emerald-500/10 text-emerald-700 dark:text-emerald-300"
                      : "border-destructive/40 bg-destructive/10 text-destructive"
                  }`}
                >
                  {testResult.ok ? (
                    <CheckCircle2 className="mt-0.5 size-4 shrink-0" />
                  ) : (
                    <AlertCircle className="mt-0.5 size-4 shrink-0" />
                  )}
                  <div className="flex-1">
                    <div className="font-semibold">{testResult.ok ? "Judge Answered" : "Judge Test Failed"}</div>
                    <div className="mt-0.5">{testResult.message}</div>
                  </div>
                </div>
              )}
            </CardContent>

            <CardFooter className="flex flex-wrap items-center gap-3">
              <Button type="submit" disabled={saving}>
                {saving && <Loader2 className="size-4 animate-spin mr-1.5" />}
                Save Configuration
              </Button>

              <Button
                type="button"
                variant="outline"
                onClick={handleTest}
                disabled={testing || !providerId || !model.trim()}
                className="gap-1.5"
              >
                {testing ? (
                  <Loader2 className="size-4 animate-spin" />
                ) : (
                  <PlugZap className="size-4" />
                )}
                Test Judge
              </Button>
            </CardFooter>
          </Card>
        </form>
      </div>
    </>
  )
}
