"use client"

import { useCallback, useEffect, useState } from "react"
import { AlertCircle, CheckCircle2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { ApiError } from "@/lib/api"
import { listProviders, reorderProviders } from "./providers-api"
import { ProviderRow } from "./ProviderRow"
import type { Message, ProviderKind, ProviderProfile } from "./providers-model"

const UNSUPPORTED_TEXT =
  "Update Eling on this instance to manage AI providers. Its version does not support the provider list yet."

const describeError = (error: unknown): string => (error instanceof Error ? error.message : "Request failed.")

/** A backend that predates the route answers 404, or a page instead of the envelope. */
const isUnsupported = (error: unknown): boolean =>
  error instanceof ApiError && (error.status === 404 || error.code === "invalid_response")

/** Settings > AI Providers: the list in the order it is tried, and adding, editing, removing and ordering. */
export function ProvidersCard() {
  const [profiles, setProfiles] = useState<ProviderProfile[] | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [unsupported, setUnsupported] = useState(false)
  const [choosing, setChoosing] = useState(false)
  const [draftKind, setDraftKind] = useState<ProviderKind | null>(null)
  const [message, setMessage] = useState<Message | null>(null)

  const load = useCallback(async () => {
    try {
      setProfiles(await listProviders())
      setLoadError(null)
      setUnsupported(false)
    } catch (error) {
      if (isUnsupported(error)) setUnsupported(true)
      else setLoadError(describeError(error))
    }
  }, [])

  useEffect(() => {
    const timer = setTimeout(() => {
      void load()
    }, 0)
    return () => clearTimeout(timer)
  }, [load])

  // Only a card that never loaded: a reload would overwrite what is being typed.
  useBackendRecovery(() => {
    if (profiles === null && !unsupported) void load()
  })

  useEffect(() => {
    if (message === null) return
    const timer = setTimeout(() => setMessage(null), 8000)
    return () => clearTimeout(timer)
  }, [message])

  const replace = (saved: ProviderProfile) =>
    setProfiles((list) => list?.map((profile) => (profile.id === saved.id ? saved : profile)) ?? null)

  const added = (created: ProviderProfile) => {
    setProfiles((list) => [...(list ?? []), created])
    setDraftKind(null)
    setMessage({ type: "success", text: `“${created.name}” was added.` })
  }

  const removed = (id: string) => {
    setProfiles((list) => list?.filter((profile) => profile.id !== id) ?? null)
    const name = profiles?.find((profile) => profile.id === id)?.name ?? "The provider"
    setMessage({ type: "success", text: `“${name}” was removed.` })
  }

  const move = async (id: string, direction: -1 | 1) => {
    if (!profiles) return
    const index = profiles.findIndex((profile) => profile.id === id)
    const target = index + direction
    if (index < 0 || target < 0 || target >= profiles.length) return
    const ids = profiles.map((profile) => profile.id)
    ids.splice(index, 1)
    ids.splice(target, 0, id)
    try {
      setProfiles(await reorderProviders(ids))
      setMessage(null)
    } catch (error) {
      // The list changed somewhere else: show what the backend has now.
      setMessage({ type: "error", text: `Order not saved: ${describeError(error)}` })
      void load()
    }
  }

  const beginDraft = (kind: ProviderKind) => {
    setChoosing(false)
    setDraftKind(kind)
    setMessage(null)
  }

  const loaded = profiles !== null && !unsupported

  return (
    <Card>
      <CardHeader className="border-b">
        <CardTitle className="text-base">AI Providers</CardTitle>
        <CardDescription>
          Providers that chats can use, tried in this order. The first one that is on and set up is the default.
        </CardDescription>
      </CardHeader>

      <CardContent className="flex flex-col gap-4 pt-4">
        {message ? (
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
            <div className="min-w-0 flex-1 break-words">{message.text}</div>
          </div>
        ) : null}

        {unsupported ? <p className="text-sm text-muted-foreground">{UNSUPPORTED_TEXT}</p> : null}
        {loadError ? <p className="text-sm text-destructive">Could not load the providers: {loadError}</p> : null}
        {profiles === null && !unsupported && !loadError ? (
          <p className="text-sm text-muted-foreground">Loading providers…</p>
        ) : null}

        {loaded && profiles.length === 0 && draftKind === null ? (
          <p className="text-sm text-muted-foreground">No provider yet. Add one to let chats use it.</p>
        ) : null}

        {loaded && profiles.length > 0 ? (
          <ul className="flex flex-col gap-3">
            {profiles.map((profile, index) => (
              <ProviderRow
                key={profile.id}
                profile={profile}
                isFirst={index === 0}
                isLast={index === profiles.length - 1}
                onSaved={replace}
                onCreated={added}
                onRemoved={removed}
                onMove={(id, direction) => void move(id, direction)}
                onDiscard={() => setDraftKind(null)}
              />
            ))}
          </ul>
        ) : null}

        {loaded && draftKind !== null ? (
          <ul>
            <ProviderRow
              profile={null}
              draftKind={draftKind}
              isFirst
              isLast
              onSaved={replace}
              onCreated={added}
              onRemoved={removed}
              onMove={() => undefined}
              onDiscard={() => setDraftKind(null)}
            />
          </ul>
        ) : null}

        {loaded && draftKind === null ? (
          choosing ? (
            <div className="flex flex-wrap items-center gap-2">
              <Button size="sm" variant="outline" onClick={() => beginDraft("api")}>
                API provider
              </Button>
              <Button size="sm" variant="outline" onClick={() => beginDraft("claude-code")}>
                Claude Code
              </Button>
              <Button size="sm" variant="ghost" onClick={() => setChoosing(false)}>
                Cancel
              </Button>
            </div>
          ) : (
            <Button size="sm" className="w-fit" onClick={() => setChoosing(true)}>
              Add provider
            </Button>
          )
        ) : null}
      </CardContent>
    </Card>
  )
}
