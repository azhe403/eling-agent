"use client"

import { Fragment, useCallback, useEffect, useState } from "react"
import Link from "next/link"
import { Clock, ShieldCheck, Trash2 } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"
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
  permittedRedisOperations,
  permittedSqlOperations,
  parsePayload,
  type ApprovalConnection,
  type ApprovalGrant,
  type ApprovalRequest,
  type ApprovalSnapshot,
  type AutoAllow,
} from "./approvals-client"
import { EnableWriteDialog, type WritePermissions } from "./EnableWriteDialog"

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

/** The grant lengths offered; a grant is minutes, not a free number. */
const GRANT_MINUTES = [10, 15, 30, 60]

// Not a legal connection id: it stands for "nothing chosen yet", so the
// trigger can show the placeholder instead of an empty option.
const NO_CONNECTION = "\u0000none"

function message(e: unknown): string {
  return e instanceof Error ? e.message : String(e)
}

function minutesLeft(iso: string): number {
  return Math.max(0, Math.ceil((new Date(iso).getTime() - Date.now()) / 60000))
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

  const revoke = (connectionId: string) =>
    void run(connectionId, () => approvalsApi.revoke(connectionId))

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
  // A delete is the one irreversible operation, so it reads differently:
  // destructive badge and border, plus a trash mark on the operation.
  const isDelete = request.operation === "redis.delete" || request.operation === "db.delete"

  return (
    <li
      aria-label={`${request.operation} on ${request.connectionName}`}
      data-tone={isDelete ? "danger" : "request"}
      className={
        isDelete
          ? "flex flex-col gap-3 rounded-xl border border-destructive/40 bg-destructive/5 p-4"
          : "flex flex-col gap-3 rounded-xl border bg-card p-4"
      }
    >
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant={isDelete ? "destructive" : "secondary"} className="font-mono">
          {isDelete && <Trash2 aria-hidden />}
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
          variant={isDelete ? "destructive" : "default"}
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

/** The known payload fields when the text is a JSON object, the raw text otherwise. */
function PayloadDetails({ payload }: { payload: string }) {
  const fields = parsePayload(payload)
  const rows: Array<[string, string]> = []
  const sql = fields && typeof fields.sql === "string" && fields.sql.length > 0 ? fields.sql : null
  if (fields) {
    if (typeof fields.key === "string" && fields.key.length > 0) rows.push(["Key", fields.key])
    if (typeof fields.database === "number" || (typeof fields.database === "string" && fields.database.length > 0)) {
      rows.push(["Database", String(fields.database)])
    }
    if (typeof fields.ttlSeconds === "number") rows.push(["TTL", `${fields.ttlSeconds}s`])
    if (typeof fields.persist === "boolean") rows.push(["Persist", fields.persist ? "yes" : "no"])
    if (typeof fields.valuePreview === "string" && fields.valuePreview.length > 0) {
      rows.push(["Value", fields.valuePreview])
    }
    if (typeof fields.verb === "string" && fields.verb.length > 0) rows.push(["Verb", fields.verb])
    if (typeof fields.maxAffectedRows === "number") rows.push(["Row limit", String(fields.maxAffectedRows)])
    if (typeof fields.identity === "string" && fields.identity.length > 0) {
      rows.push(["Identity", fields.identity])
    }
  }

  if (rows.length === 0 && !sql) {
    return (
      <pre className="max-h-40 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
        {payload}
      </pre>
    )
  }

  return (
    <div className="flex flex-col gap-2">
      {sql ? (
        <pre className="max-h-52 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
          {sql}
        </pre>
      ) : null}
      {rows.length > 0 ? (
        <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-xs">
          {rows.map(([label, value]) => (
            <Fragment key={label}>
              <dt className="uppercase tracking-wide text-muted-foreground">{label}</dt>
              <dd className="min-w-0 font-mono break-all text-foreground">{value}</dd>
            </Fragment>
          ))}
        </dl>
      ) : null}
    </div>
  )
}

function GrantPanel({
  connections,
  grants,
  busy,
  onGrant,
  onRevoke,
  onConnectionsChanged,
}: {
  connections: ApprovalConnection[]
  grants: ApprovalGrant[]
  busy: boolean
  onGrant: (connectionId: string, autoAllow: AutoAllow) => void
  onRevoke: (connectionId: string) => void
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
  const offered = connection ? [...permittedRedisOperations(connection), ...permittedSqlOperations(connection)] : []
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
  const enableWrite = async (permissions: WritePermissions) => {
    if (!connection) return
    setWriteBusy(true)
    setWriteFailure(null)
    try {
      await approvalsApi.setConnectionPermissions(connection.id, permissions)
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
              <SelectContent alignItemWithTrigger={false}>
                {connections.map((row) => (
                  <SelectItem key={row.id} value={row.id} className="cursor-pointer">
                    {row.name} · {row.environment}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="grid gap-1">
            <Label htmlFor="grant-minutes">Minutes</Label>
            <Select
              value={minutes}
              onValueChange={(next) => setMinutes(next ?? String(DEFAULT_GRANT_MINUTES))}
              disabled={offered.length === 0}
            >
              <SelectTrigger id="grant-minutes" className="w-24 cursor-pointer" aria-label="Minutes">
                <SelectValue>{() => minutes}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                {GRANT_MINUTES.map((value) => (
                  <SelectItem key={value} value={String(value)} className="cursor-pointer">
                    {value}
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
                      onConfirm={(permissions) => void enableWrite(permissions)}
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
                <li key={grant.connectionId} className="flex flex-wrap items-center gap-2 rounded-lg border p-2 text-sm">
                  <span className="font-medium">
                    {connections.find((row) => row.id === grant.connectionId)?.name ?? grant.connectionId}
                  </span>
                  <span className="font-mono text-xs text-muted-foreground">
                    {grant.operations.join(", ")}
                  </span>
                  <span className="text-xs text-muted-foreground">{minutesLeft(grant.expiresAt)} min left</span>
                  <Button
                    variant="outline"
                    size="sm"
                    className="ml-auto"
                    disabled={busy}
                    onClick={() => onRevoke(grant.connectionId)}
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
