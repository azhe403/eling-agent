"use client"

import { useCallback, useEffect, useState } from "react"
import { ArrowDown, ArrowUp, Loader2 } from "lucide-react"

import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Switch } from "@/components/ui/switch"
import { ApiError } from "@/lib/api"
import {
  createProvider,
  deleteProvider,
  fetchProviderModels,
  providerStatus,
  testProvider,
  updateProvider,
} from "./providers-api"
import {
  KIND_LABEL,
  claudeSignInCommand,
  keyWouldBeDropped,
  statusHelp,
  statusLabel,
  summaryOf,
  type Message,
  type ProviderChange,
  type ProviderKind,
  type ProviderProfile,
  type ProviderStatus,
} from "./providers-model"
import { ClaudeInstallPanel } from "./ClaudeInstallPanel"
import { ProviderModels } from "./ProviderModels"

interface ProviderRowProps {
  /** Null for a provider that is not saved yet. */
  profile: ProviderProfile | null
  draftKind?: ProviderKind
  isFirst: boolean
  isLast: boolean
  onSaved: (profile: ProviderProfile) => void
  onCreated: (profile: ProviderProfile) => void
  onRemoved: (id: string) => void
  onMove: (id: string, direction: -1 | 1) => void
  onDiscard: () => void
}

interface Form {
  name: string
  baseUrl: string
  model: string
  programPath: string
  /** Only what is typed here; it is never filled from the stored value. */
  apiKey: string
}

const EMPTY_FORM: Form = { name: "", baseUrl: "", model: "", programPath: "", apiKey: "" }

const formFrom = (profile: ProviderProfile): Form => ({
  name: profile.name,
  baseUrl: profile.baseUrl ?? "",
  model: profile.model ?? "",
  programPath: profile.programPath ?? "",
  apiKey: "",
})

/** What saving sends. A blank key is left out, so the stored one is kept. */
const editChange = (form: Form, kind: ProviderKind): ProviderChange =>
  kind === "api"
    ? {
        name: form.name.trim(),
        baseUrl: form.baseUrl.trim(),
        model: form.model.trim(),
        apiKey: form.apiKey || undefined,
      }
    : { name: form.name.trim(), programPath: form.programPath.trim(), model: form.model.trim() }

/** What a test sends: the form as typed, used without being saved. */
const testChange = (form: Form, kind: ProviderKind): ProviderChange =>
  kind === "api"
    ? { baseUrl: form.baseUrl.trim(), model: form.model.trim(), apiKey: form.apiKey || undefined }
    : { programPath: form.programPath.trim(), model: form.model.trim() }

const describeError = (error: unknown): string => (error instanceof Error ? error.message : "Request failed.")

/** One provider: its state, its actions, and its editor with the models. A new provider is a row without a profile. */
export function ProviderRow({
  profile,
  draftKind,
  isFirst,
  isLast,
  onSaved,
  onCreated,
  onRemoved,
  onMove,
  onDiscard,
}: ProviderRowProps) {
  const isDraft = profile === null
  const kind: ProviderKind = profile?.kind ?? draftKind ?? "api"
  const [editing, setEditing] = useState(isDraft)
  const [form, setForm] = useState<Form>(EMPTY_FORM)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [modelMessage, setModelMessage] = useState<Message | null>(null)
  const [status, setStatus] = useState<ProviderStatus | null>(null)
  const [statusFailed, setStatusFailed] = useState(false)
  const [statusError, setStatusError] = useState("")
  const [checking, setChecking] = useState(false)
  const [removeOpen, setRemoveOpen] = useState(false)

  const id = profile?.id
  const enabled = profile?.enabled ?? false

  const loadStatus = useCallback(async () => {
    if (!id || !enabled) {
      setStatus(null)
      setStatusFailed(false)
      return
    }
    setChecking(true)
    try {
      setStatus(await providerStatus(id))
      setStatusFailed(false)
    } catch (error) {
      setStatusFailed(true)
      setStatusError(describeError(error))
    } finally {
      setChecking(false)
    }
  }, [id, enabled])

  useEffect(() => {
    const timer = setTimeout(() => void loadStatus(), 0)
    return () => clearTimeout(timer)
  }, [loadStatus])

  const persist = async (change: ProviderChange): Promise<ProviderProfile | null> => {
    if (!profile) return null
    setBusy(true)
    setMessage(null)
    try {
      const saved = await updateProvider(profile.id, change)
      onSaved(saved)
      return saved
    } catch (error) {
      setMessage({ type: "error", text: `Not saved: ${describeError(error)}` })
      return null
    } finally {
      setBusy(false)
    }
  }

  const startEdit = () => {
    if (!profile) return
    setForm(formFrom(profile))
    setMessage(null)
    setEditing(true)
  }

  const cancel = () => {
    if (!profile) {
      onDiscard()
      return
    }
    setForm(formFrom(profile))
    setEditing(false)
    setMessage(null)
  }

  const saveEdit = async () => {
    if (!profile) return
    if (form.name.trim() === "") {
      setMessage({ type: "error", text: "Give this provider a name." })
      return
    }
    const hadKey = profile.hasKey
    const saved = await persist(editChange(form, profile.kind))
    if (!saved) return
    // The key field is cleared at once; the stored key is never shown again.
    setForm(formFrom(saved))
    setMessage({
      type: "success",
      text: hadKey && !saved.hasKey ? "Saved. The stored key was removed because the address changed." : "Saved.",
    })
    void loadStatus()
  }

  const createDraft = async () => {
    if (form.name.trim() === "") {
      setMessage({ type: "error", text: "Give this provider a name." })
      return
    }
    setBusy(true)
    setMessage(null)
    try {
      const created = await createProvider({ kind, enabled: true, ...editChange(form, kind) })
      setForm(EMPTY_FORM)
      onCreated(created)
    } catch (error) {
      setMessage({ type: "error", text: `Not saved: ${describeError(error)}` })
    } finally {
      setBusy(false)
    }
  }

  const test = async () => {
    if (!profile) return
    setBusy(true)
    setMessage(null)
    try {
      const result = await testProvider(profile.id, testChange(form, profile.kind))
      setMessage(
        result.ok
          ? { type: "success", text: `Works. ${result.message}`.trimEnd() }
          : { type: "error", text: `Test failed: ${result.message}` },
      )
    } catch (error) {
      setMessage({ type: "error", text: `Test failed: ${describeError(error)}` })
    } finally {
      setBusy(false)
    }
  }

  const toggleEnabled = () => {
    if (!profile) return
    void persist({ enabled: !profile.enabled })
  }

  const loadModels = async () => {
    if (!profile) return
    setBusy(true)
    setModelMessage(null)
    try {
      const list = await fetchProviderModels(profile.id)
      onSaved({
        ...profile,
        modelsCached: list.models,
        contextSizes: list.contextSizes ?? profile.contextSizes,
        estimatedContextSizes: list.estimatedContextSizes ?? profile.estimatedContextSizes,
        modelLabels: list.modelLabels ?? profile.modelLabels,
      })
      const count = list.models.length
      setModelMessage({
        type: "success",
        text:
          count === 0
            ? "The provider returned no models. You can still type one."
            : `${count} model${count === 1 ? "" : "s"} loaded.`,
      })
    } catch (error) {
      setModelMessage({ type: "error", text: `Could not load models: ${describeError(error)}` })
    } finally {
      setBusy(false)
    }
  }

  const chooseModel = async (model: string) => {
    const saved = await persist({ model })
    if (saved) setForm((current) => ({ ...current, model: saved.model ?? "" }))
  }

  const remove = async () => {
    if (!profile) return
    setBusy(true)
    try {
      await deleteProvider(profile.id)
      onRemoved(profile.id)
    } catch (error) {
      // Already gone is what the user asked for.
      if (error instanceof ApiError && error.status === 404) {
        onRemoved(profile.id)
        return
      }
      setRemoveOpen(false)
      setMessage({ type: "error", text: `Not removed: ${describeError(error)}` })
    } finally {
      setBusy(false)
    }
  }

  const name = profile?.name ?? "New provider"
  const losesKey = profile !== null && editing && keyWouldBeDropped(profile, form.baseUrl) && form.apiKey === ""
  const chosen = form.model.trim()
  const stateText = profile ? statusLabel(profile, status, statusFailed, checking) : "Not saved yet"
  const help = profile
    ? statusFailed
      ? `Could not check it: ${statusError}`
      : statusHelp(profile, status)
    : ""
  const isClaude = kind === "claude-code"
  const tone =
    !profile || !profile.enabled || checking || (status === null && !statusFailed)
      ? "text-muted-foreground"
      : statusFailed || status?.state === "error"
        ? "text-destructive"
        : status?.state === "ok"
          ? "text-emerald-700 dark:text-emerald-300"
          : "text-amber-700 dark:text-amber-300"

  return (
    <li className="flex flex-col gap-3 rounded-xl border p-4">
      <div className="flex flex-wrap items-start gap-3">
        <div className="flex min-w-0 flex-1 flex-col gap-1">
          <div className="flex flex-wrap items-center gap-2">
            <span className="truncate font-medium">{name}</span>
            <Badge variant="outline">{KIND_LABEL[kind]}</Badge>
            {profile?.isDefault && profile.enabled ? <Badge>Default</Badge> : null}
          </div>
          {profile ? <span className="text-xs text-muted-foreground">{summaryOf(profile)}</span> : null}
          <span className={`text-xs font-medium ${tone}`}>{stateText}</span>
          {profile?.programPath ? (
            <span className="truncate text-xs text-muted-foreground">Program: {profile.programPath}</span>
          ) : null}
          {help ? <p className="text-xs text-muted-foreground">{help}</p> : null}
          {isClaude && profile?.enabled && status?.state === "not_signed_in" ? (
            <code className="w-fit max-w-full break-all rounded bg-muted px-2 py-1 font-mono text-xs">
              {claudeSignInCommand(status.path ?? profile.programPath)}
            </code>
          ) : null}
        </div>

        {profile ? (
          <label className="flex items-center gap-2 text-xs text-muted-foreground">
            <Switch
              checked={profile.enabled}
              disabled={busy}
              onCheckedChange={toggleEnabled}
              aria-label={`Use ${profile.name}`}
            />
            Enabled
          </label>
        ) : null}
      </div>

      {profile && isClaude && profile.enabled && status?.state === "not_installed" && !profile.programPath ? (
        <ClaudeInstallPanel onFinished={() => void loadStatus()} />
      ) : null}

      {profile && !editing ? (
        <div className="flex flex-wrap items-center gap-1.5">
          <Button size="sm" variant="outline" disabled={busy} onClick={startEdit}>
            Edit
          </Button>
          <Button size="sm" variant="outline" disabled={busy} onClick={() => void test()}>
            {busy ? <Loader2 className="animate-spin" /> : null}
            Test
          </Button>
          {isClaude ? (
            <Button size="sm" variant="outline" disabled={busy || checking || !profile.enabled} onClick={() => void loadStatus()}>
              Check again
            </Button>
          ) : null}
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label={`Move ${profile.name} up`}
            title="Move up"
            disabled={busy || isFirst}
            onClick={() => onMove(profile.id, -1)}
          >
            <ArrowUp />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label={`Move ${profile.name} down`}
            title="Move down"
            disabled={busy || isLast}
            onClick={() => onMove(profile.id, 1)}
          >
            <ArrowDown />
          </Button>
          <Button size="sm" variant="destructive" className="ml-auto" disabled={busy} onClick={() => setRemoveOpen(true)}>
            Remove
          </Button>
        </div>
      ) : null}

      {message ? (
        <p className={message.type === "error" ? "text-xs text-destructive" : "text-xs text-muted-foreground"}>
          {message.text}
        </p>
      ) : null}

      {editing ? (
        <div className="flex flex-col gap-3 border-t pt-3">
          <div className="grid gap-3 sm:grid-cols-2">
            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-muted-foreground">Name</span>
              <Input
                value={form.name}
                maxLength={64}
                onChange={(event) => setForm({ ...form, name: event.target.value })}
                autoComplete="off"
              />
            </label>

            {kind === "api" ? (
              <>
                <label className="flex flex-col gap-1.5 sm:col-span-2">
                  <span className="text-xs font-medium text-muted-foreground">Base URL</span>
                  <Input
                    value={form.baseUrl}
                    placeholder="https://"
                    onChange={(event) => setForm({ ...form, baseUrl: event.target.value })}
                    spellCheck={false}
                    autoComplete="off"
                  />
                </label>
                <label className="flex flex-col gap-1.5">
                  <span className="text-xs font-medium text-muted-foreground">API key</span>
                  <Input
                    type="password"
                    value={form.apiKey}
                    onChange={(event) => setForm({ ...form, apiKey: event.target.value })}
                    placeholder={losesKey ? "Enter the key for this address" : profile?.hasKey ? "Stored - leave blank to keep" : "Only if the server needs one"}
                    autoComplete="new-password"
                  />
                </label>
                {losesKey ? (
                  <p className="text-xs text-amber-700 sm:col-span-2 dark:text-amber-300">
                    The stored key belongs to the previous address. Saving removes it, so enter the key again if this server needs one.
                  </p>
                ) : null}
              </>
            ) : (
              <label className="flex flex-col gap-1.5 sm:col-span-2">
                <span className="text-xs font-medium text-muted-foreground">Program path</span>
                <Input
                  value={form.programPath}
                  placeholder="Empty finds claude automatically"
                  onChange={(event) => setForm({ ...form, programPath: event.target.value })}
                  spellCheck={false}
                  autoComplete="off"
                />
              </label>
            )}

            {isDraft ? (
              <label className="flex flex-col gap-1.5">
                <span className="text-xs font-medium text-muted-foreground">Model</span>
                <Input
                  value={form.model}
                  placeholder={isClaude ? "Empty uses the default" : "Model name"}
                  onChange={(event) => setForm({ ...form, model: event.target.value })}
                  spellCheck={false}
                  autoComplete="off"
                />
              </label>
            ) : null}
          </div>

          {profile && kind === "api" && profile.hasKey && !losesKey ? (
            <p className="text-xs text-muted-foreground">A key is stored. It is never shown; leave the field blank to keep it.</p>
          ) : null}

          <div className="flex flex-wrap gap-2">
            <Button size="sm" onClick={() => void (profile ? saveEdit() : createDraft())} disabled={busy}>
              {busy ? <Loader2 className="animate-spin" /> : null}
              Save
            </Button>
            {profile ? (
              <Button size="sm" variant="outline" onClick={() => void test()} disabled={busy}>
                Test
              </Button>
            ) : null}
            <Button size="sm" variant="ghost" onClick={cancel} disabled={busy}>
              Cancel
            </Button>
          </div>

          {profile ? (
            <ProviderModels
              profile={profile}
              chosen={chosen}
              busy={busy}
              message={modelMessage}
              onLoad={() => void loadModels()}
              onChoose={(model) => void chooseModel(model)}
              onHiddenChange={(hidden) => void persist({ hiddenModels: hidden })}
              onSizesChange={(sizes) => void persist({ manualContextSizes: sizes })}
            />
          ) : null}
        </div>
      ) : null}

      {profile ? (
        <AlertDialog open={removeOpen} onOpenChange={setRemoveOpen}>
          <AlertDialogContent className="w-[94vw] sm:max-w-lg">
            <AlertDialogHeader>
              <AlertDialogTitle>Remove “{profile.name}”?</AlertDialogTitle>
              <AlertDialogDescription>
                Its settings are deleted. Chats that use it keep their messages.
              </AlertDialogDescription>
            </AlertDialogHeader>
            <AlertDialogFooter>
              <AlertDialogCancel>Cancel</AlertDialogCancel>
              <AlertDialogAction onClick={() => void remove()} disabled={busy}>
                Remove
              </AlertDialogAction>
            </AlertDialogFooter>
          </AlertDialogContent>
        </AlertDialog>
      ) : null}
    </li>
  )
}
