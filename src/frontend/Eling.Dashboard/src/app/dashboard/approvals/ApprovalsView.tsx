"use client"

import { useCallback, useEffect, useState } from "react"
import Link from "next/link"
import { Clock, ShieldCheck, Trash2 } from "lucide-react"

import { TimeLeft } from "@/components/approvals/time-left"
import { DashboardHeader } from "@/components/dashboard-header"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { useDbApprovalStream } from "@/hooks/use-db-approval-stream"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardAction, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { relativeTime } from "@/lib/date-utils"

import {
  approvalsApi,
  hasAgentWriteOperations,
  isDestructiveRequest,
  permittedMongoOperations,
  permittedRabbitMqOperations,
  permittedRedisOperations,
  permittedSqlOperations,
  type ApprovalConnection,
  type ApprovalGrant,
  type ApprovalRequest,
  type ApprovalSnapshot,
  type AutoAllow,
  type ReadOnlyClear,
} from "./approvals-client"
import { EnableWriteDialog, type RabbitMqPermissions, type RedisPermissions, type WritePermissions } from "./EnableWriteDialog"
import { PayloadDetails } from "./PayloadDetails"

/**
 * The shared tool-approval queue: agent tool calls waiting for a person,
 * the active auto-allow grants and the machine-wide wait limit.
 *
 * The page reloads on the approval stream's signal (it falls back to slow
 * polling while the stream is down), and every decision also reloads at once.
 * Grants are only offered for what the selected connection permits - a Redis
 * operation needs its own flag, and a Production connection is never
 * auto-allowed.
 */

const DEFAULT_GRANT_MINUTES = 10

/** The grant lengths offered, in minutes; the longest is 6 hours. */
const GRANT_MINUTES = [10, 15, 30, 60, 180, 360]

function durationLabel(minutes: number): string {
  if (minutes < 60) return `${minutes} minutes`
  return minutes === 60 ? "1 hour" : `${minutes / 60} hours`
}

// Not a legal connection id: it stands for "nothing chosen yet", so the
// trigger can show the placeholder instead of an empty option.
const NO_CONNECTION = "\u0000none"

function message(e: unknown): string {
  return e instanceof Error ? e.message : String(e)
}

export function ApprovalsView() {
  const [snapshot, setSnapshot] = useState<ApprovalSnapshot | null>(null)
  const [connections, setConnections] = useState<ApprovalConnection[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const [busy, setBusy] = useState<string | null>(null)

  const reload = useCallback(async () => {
    try {
      setSnapshot(await approvalsApi.list())
      setError(null)
    } catch (e) {
      setError(message(e))
    } finally {
      setLoading(false)
    }
  }, [])

  // The queue signals every meaningful change; reload on each signal. The
  // first load is deferred one tick so the effect body does not set state
  // synchronously (react-hooks/set-state-in-effect); it still runs at once.
  useEffect(() => {
    const first = setTimeout(() => void reload(), 0)
    return () => clearTimeout(first)
  }, [reload])

  useDbApprovalStream(() => void reload())

  // Reads the connection list; the write-access dialog calls it again after
  // saving so the callout and the grant controls follow the new permissions.
  const loadConnections = useCallback(async () => {
    try {
      setConnections(await approvalsApi.connections())
    } catch (e) {
      setActionError(`The connection list failed to load (${message(e)}).`)
    }
  }, [])

  useEffect(() => {
    const first = setTimeout(() => void loadConnections(), 0)
    return () => clearTimeout(first)
  }, [loadConnections])

  useBackendRecovery(() => {
    setActionError(null)
    void reload()
    void loadConnections()
  })

  /** Run one mutation, then reload the queue so the page reflects the server. */
  const run = useCallback(
    async (key: string, action: () => Promise<unknown>) => {
      setBusy(key)
      setActionError(null)
      try {
        await action()
        await reload()
      } catch (e) {
        setActionError(message(e))
      } finally {
        setBusy(null)
      }
    },
    [reload],
  )

  const decide = (request: ApprovalRequest, approve: boolean) =>
    void run(request.id, () =>
      approve ? approvalsApi.approve(request.id) : approvalsApi.deny(request.id),
    )

  const grant = (connectionId: string, autoAllow: AutoAllow) =>
    void run(connectionId, () => approvalsApi.grant(connectionId, autoAllow))

  const revoke = (grant: ApprovalGrant) =>
    void run(grant.connectionId, () => approvalsApi.revoke(grant))

  const saveSettings = async (waitSeconds: number) => {
    await run("settings", () => approvalsApi.saveSettings(waitSeconds))
  }

  const requests = snapshot?.requests ?? []
  const grants = snapshot?.grants ?? []

  return (
    <div className="flex w-full flex-col">
      <DashboardHeader label="Approvals" />
      <div className="flex min-w-0 flex-1 flex-col gap-4 p-4">
        {error && (
          <div role="alert" className="rounded-lg border border-destructive/50 bg-destructive/10 p-3 text-sm text-destructive">
            The approval queue failed to load ({error}). It retries on the next change signal.
          </div>
        )}
        {actionError && (
          <div role="alert" className="rounded-lg border border-destructive/50 bg-destructive/10 p-3 text-sm text-destructive">
            {actionError}
          </div>
        )}

        {loading && snapshot === null && <Skeleton className="h-32 w-full rounded-xl" />}

        <Card>
          <CardHeader>
            <CardTitle>Waiting for a decision</CardTitle>
            <CardAction>
              <Badge variant="secondary">{requests.length}</Badge>
            </CardAction>
          </CardHeader>
          <CardContent>
            {snapshot !== null && requests.length === 0 && (
              <div className="flex min-h-[120px] items-center justify-center rounded-xl border border-dashed p-6 text-center text-sm text-muted-foreground">
                Nothing is waiting. Agent tool calls that need a person appear here, and they give up
                after about a minute.
              </div>
            )}
            <ul className="flex flex-col gap-3">
              {requests.map((request) => (
                <RequestCard
                  key={request.id}
                  request={request}
                  busy={busy === request.id}
                  onDecide={decide}
                />
              ))}
            </ul>
          </CardContent>
        </Card>

        <GrantPanel
          connections={connections}
          grants={grants}
          busy={busy !== null}
          onGrant={grant}
          onRevoke={revoke}
          onExpired={() => void reload()}
          onConnectionsChanged={loadConnections}
        />

        {snapshot && (
          <SettingsCard
            waitSeconds={snapshot.settings.waitSeconds}
            busy={busy === "settings"}
            onSave={saveSettings}
          />
        )}
      </div>
    </div>
  )
}

function RequestCard({
  request,
  busy,
  onDecide,
}: {
  request: ApprovalRequest
  busy: boolean
  onDecide: (request: ApprovalRequest, approve: boolean) => void
}) {
  // A delete or a drop cannot be undone, so it reads differently:
  // destructive badge and border, plus a trash mark on the operation.
  const isDestructive = isDestructiveRequest(request)

  return (
    <li
      aria-label={`${request.operation} on ${request.connectionName}`}
      data-tone={isDestructive ? "danger" : "request"}
      className={
        isDestructive
          ? "flex flex-col gap-3 rounded-xl border border-destructive/40 bg-destructive/5 p-4"
          : "flex flex-col gap-3 rounded-xl border bg-card p-4"
      }
    >
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant={isDestructive ? "destructive" : "secondary"} className="font-mono">
          {isDestructive && <Trash2 aria-hidden />}
          {request.operation}
        </Badge>
        <span className="text-sm font-medium">{request.connectionName}</span>
        <Badge variant={request.environment === "Production" ? "destructive" : "outline"}>
          {request.environment}
        </Badge>
        <span className="ml-auto inline-flex items-center gap-1 text-xs text-muted-foreground" title={request.createdAt}>
          <Clock className="size-3.5" aria-hidden />
          asked {relativeTime(request.createdAt)}
        </span>
      </div>

      <div>
        <p className="text-xs text-muted-foreground">Reason</p>
        <p className="text-sm wrap-anywhere">{request.reason}</p>
      </div>

      <PayloadDetails payload={request.payload} />

      <div className="flex justify-end gap-2">
        <Button variant="outline" size="sm" disabled={busy} onClick={() => onDecide(request, false)}>
          Deny
        </Button>
        <Button
          variant={isDestructive ? "destructive" : "default"}
          size="sm"
          disabled={busy}
          onClick={() => onDecide(request, true)}
        >
          Approve
        </Button>
      </div>
    </li>
  )
}

function GrantPanel({
  connections,
  grants,
  busy,
  onGrant,
  onRevoke,
  onExpired,
  onConnectionsChanged,
}: {
  connections: ApprovalConnection[]
  grants: ApprovalGrant[]
  busy: boolean
  onGrant: (connectionId: string, autoAllow: AutoAllow) => void
  onRevoke: (grant: ApprovalGrant) => void
  /** A grant ran out; the list is stale. */
  onExpired: () => void
  /** Re-reads the connection list after write access was enabled here. */
  onConnectionsChanged: () => Promise<void>
}) {
  const [connectionId, setConnectionId] = useState("")
  const [operations, setOperations] = useState<string[]>([])
  const [minutes, setMinutes] = useState(String(DEFAULT_GRANT_MINUTES))
  const [writeDialogOpen, setWriteDialogOpen] = useState(false)
  const [writeBusy, setWriteBusy] = useState(false)
  const [writeFailure, setWriteFailure] = useState<string | null>(null)

  const connection = connections.find((row) => row.id === connectionId) ?? null
  const offered = connection
    ? [...permittedRedisOperations(connection), ...permittedSqlOperations(connection), ...permittedRabbitMqOperations(connection), ...permittedMongoOperations(connection)]
    : []
  const duration = Number(minutes)
  const canGrant =
    connection !== null &&
    operations.length > 0 &&
    Number.isFinite(duration) &&
    duration >= 1

  // A new connection has its own permission set; drop the old selection.
  const choose = (id: string) => {
    setConnectionId(id)
    setOperations([])
  }

  const toggle = (operation: string, on: boolean) => {
    setOperations((current) =>
      on ? [...current, operation] : current.filter((entry) => entry !== operation),
    )
  }

  // Writes the permission set through the Databases endpoint, then re-reads the
  // connections: the callout goes away and the grant controls light up.
  // A read-only connection also gets readOnly:false, and only then: the flags alone would not take effect.
  const enableWrite = async (
    permissions: WritePermissions | RabbitMqPermissions | RedisPermissions,
    clearReadOnly: boolean,
  ) => {
    if (!connection) return
    setWriteBusy(true)
    setWriteFailure(null)
    const readOnly: ReadOnlyClear = clearReadOnly ? { readOnly: false } : {}
    try {
      if (connection.provider === "Redis" && "allowRedisSet" in permissions) {
        await approvalsApi.setRedisPermissions(connection.id, { ...permissions, ...readOnly })
      } else if (connection.provider === "RabbitMq" && "allowRabbitMqPublish" in permissions) {
        await approvalsApi.setRabbitMqPermissions(connection.id, { ...permissions, ...readOnly })
      } else if ("allowAgentInsert" in permissions) {
        await approvalsApi.setConnectionPermissions(connection.id, { ...permissions, ...readOnly })
      }
      setWriteDialogOpen(false)
      await onConnectionsChanged()
    } catch (e) {
      setWriteFailure(e instanceof Error ? e.message : "Failed to save the permissions")
    } finally {
      setWriteBusy(false)
    }
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>Allow without asking</CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        <div className="flex flex-wrap items-end gap-3">
          <div className="grid min-w-0 gap-1">
            <Label htmlFor="grant-connection">Connection</Label>
            <Select
              value={connectionId || NO_CONNECTION}
              onValueChange={(next) => choose(!next || next === NO_CONNECTION ? "" : next)}
            >
              <SelectTrigger id="grant-connection" className="h-9 w-auto min-w-0 max-w-full cursor-pointer" aria-label="Connection">
                <SelectValue>
                  {() => connection ? `${connection.name} · ${connection.environment}` : "Choose a connection…"}
                </SelectValue>
              </SelectTrigger>
              <SelectContent alignItemWithTrigger={false} align="start" className="w-auto min-w-(--anchor-width) max-w-(--available-width)">
                {connections.map((row) => (
                  <SelectItem key={row.id} value={row.id} className="cursor-pointer">
                    {row.name} · {row.environment}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="grid gap-1">
            <Label htmlFor="grant-minutes">Duration</Label>
            <Select
              value={minutes}
              onValueChange={(next) => setMinutes(next ?? String(DEFAULT_GRANT_MINUTES))}
              disabled={offered.length === 0}
            >
              <SelectTrigger id="grant-minutes" className="w-32 cursor-pointer" aria-label="Duration">
                <SelectValue>{() => durationLabel(duration)}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                {GRANT_MINUTES.map((value) => (
                  <SelectItem key={value} value={String(value)} className="cursor-pointer">
                    {durationLabel(value)}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <Button
            disabled={!canGrant || busy}
            onClick={() => connection && onGrant(connection.id, { minutes: duration, operations })}
          >
            Allow
          </Button>
        </div>

        {connection &&
          (offered.length === 0 ? (
            <div
              role="status"
              className="flex flex-col gap-1 rounded-lg border border-amber-500/40 bg-amber-500/10 p-3 text-xs text-amber-700 dark:text-amber-400"
            >
              {connection.environment === "Production" ? (
                <span>Production connections cannot be auto-allowed.</span>
              ) : !hasAgentWriteOperations(connection) ? (
                <span className="font-medium">Agents have no write operations on {connection.provider} connections.</span>
              ) : (
                <>
                  <span className="font-medium">This connection is read-only for agents.</span>
                  <span>
                    Enable write access in{" "}
                    <Link href="/dashboard/databases" className="underline underline-offset-2">
                      Databases
                    </Link>{" "}
                    &gt; {connection.name} to allow mutations; this grant only skips the per-call approval.
                  </span>
                  <Button
                    size="sm"
                    variant="outline"
                    className="mt-1 w-fit cursor-pointer"
                    onClick={() => { setWriteFailure(null); setWriteDialogOpen(true) }}
                  >
                    Enable write access
                  </Button>
                  {writeDialogOpen && (
                    <EnableWriteDialog
                      connection={connection}
                      busy={writeBusy}
                      failure={writeFailure}
                      onCancel={() => setWriteDialogOpen(false)}
                      onConfirm={(permissions, clearReadOnly) => void enableWrite(permissions, clearReadOnly)}

                    />
                  )}
                </>
              )}
            </div>
          ) : (
            <div className="flex flex-wrap gap-4">
              {offered.map((operation) => (
                <Label key={operation} className="flex items-center gap-2 font-normal">
                  <Checkbox
                    checked={operations.includes(operation)}
                    onCheckedChange={(on) => toggle(operation, Boolean(on))}
                    aria-label={operation}
                  />
                  <span className="font-mono text-xs">{operation}</span>
                </Label>
              ))}
            </div>
          ))}

        {grants.length > 0 && (
          <div className="flex flex-col gap-2">
            <p className="text-xs font-medium uppercase tracking-wide text-muted-foreground">Active grants</p>
            <ul className="flex flex-col gap-2">
              {grants.map((grant) => (
                <li key={`${grant.connectionId}|${grant.createdAt}`} className="flex flex-wrap items-center gap-2 rounded-lg border p-2 text-sm">
                  <span className="font-medium">
                    {connections.find((row) => row.id === grant.connectionId)?.name ?? grant.connectionId}
                  </span>
                  <span className="font-mono text-xs text-muted-foreground">
                    {grant.operations.join(", ")}
                  </span>
                  <TimeLeft expiresAt={grant.expiresAt} onExpired={onExpired} />
                  <Button
                    variant="outline"
                    size="sm"
                    className="ml-auto"
                    disabled={busy}
                    onClick={() => onRevoke(grant)}
                  >
                    Revoke
                  </Button>
                </li>
              ))}
            </ul>
          </div>
        )}
      </CardContent>
    </Card>
  )
}

function SettingsCard({
  waitSeconds,
  busy,
  onSave,
}: {
  waitSeconds: number
  busy: boolean
  onSave: (waitSeconds: number) => Promise<void>
}) {
  // The draft keeps a half-typed value through the page's polling, and is
  // dropped after a save so the server's value shows again.
  const [draft, setDraft] = useState<string | null>(null)
  const value = draft ?? String(waitSeconds)
  const seconds = Number(value)
  const valid = Number.isInteger(seconds) && seconds >= 10 && seconds <= 300

  return (
    <Card>
      <CardHeader>
        <CardTitle>Wait limit</CardTitle>
      </CardHeader>
      <CardContent className="flex flex-wrap items-end gap-3">
        <div className="grid gap-1">
          <Label htmlFor="wait-seconds">Seconds a tool call waits (10-300)</Label>
          <Input
            id="wait-seconds"
            type="number"
            min={10}
            max={300}
            value={value}
            onChange={(e) => setDraft(e.target.value)}
            className="w-24"
          />
        </div>
        <Button
          disabled={!valid || busy}
          onClick={() => {
            void onSave(seconds).then(() => setDraft(null))
          }}
        >
          Save
        </Button>
        <p className="flex items-center gap-1 text-xs text-muted-foreground">
          <ShieldCheck className="size-3.5" aria-hidden />
          Read at the start of every tool call, machine-wide.
        </p>
      </CardContent>
    </Card>
  )
}
