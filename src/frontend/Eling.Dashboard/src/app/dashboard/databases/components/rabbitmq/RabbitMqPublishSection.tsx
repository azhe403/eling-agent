"use client"

import { useState } from "react"
import { useTheme } from "next-themes"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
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
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import type { RabbitMqExchange, RabbitMqPublishResult } from "@/app/dashboard/databases/types"
import { publishRabbitMq } from "@/app/dashboard/databases/rabbitmq-client"
import {
  RMQ_DEFAULT_EXCHANGE_LABEL,
  checkJsonPayload,
  publishResultText,
  publishTargetLabel,
} from "@/app/dashboard/databases/rabbitmq-browser"
import { RabbitMqJsonEditor } from "./RabbitMqJsonEditor"

/** The select value that stands for the default exchange, whose real name is empty. */
const DEFAULT_EXCHANGE_VALUE = "__default_exchange__"

export interface RabbitMqPublishSectionProps {
  connId: string
  connName: string
  vhost: string
  /** True when the connection grants publish and is not read-only. */
  publishAllowed: boolean
  /** The exchanges of this vhost, for the exchange choice. */
  exchanges: RabbitMqExchange[]
  /** The queue this section publishes to. Absent when the section publishes to one exchange only. */
  queue?: string
  /** The exchange: the one an exchange tab is about, or the first choice next to a queue. */
  exchange?: string
}

const message = (e: unknown): string => (e instanceof Error ? e.message : String(e))

/**
 * A publish form: a JSON body, a queue or exchange target, and a confirmation
 * before anything is sent. It only appears as enabled for a connection that
 * grants publish. The exchange name it starts with is the target a tab was
 * opened for, so that publishing from an exchange tab is prefilled.
 */
export function RabbitMqPublishSection({
  connId,
  connName,
  vhost,
  publishAllowed,
  exchanges,
  queue,
  exchange,
}: RabbitMqPublishSectionProps) {
  const { resolvedTheme } = useTheme()
  const exchangeOnly = queue === undefined
  const [target, setTarget] = useState<"queue" | "exchange">(exchangeOnly ? "exchange" : "queue")
  // null: no exchange chosen yet. The default exchange is a real choice with an empty name.
  const [chosenExchange, setChosenExchange] = useState<string | null>(exchange ?? null)
  const [routingKey, setRoutingKey] = useState("")
  const [body, setBody] = useState("{\n  \n}")
  const [confirming, setConfirming] = useState(false)
  const [publishing, setPublishing] = useState(false)
  const [publishError, setPublishError] = useState<string | null>(null)
  const [result, setResult] = useState<RabbitMqPublishResult | null>(null)

  const kind = exchangeOnly ? "exchange" : target
  const exchangeName = exchangeOnly ? (exchange ?? "") : (chosenExchange ?? "")
  const exchangeChosen = exchangeOnly || chosenExchange !== null
  const check = checkJsonPayload(body)
  const canPublish =
    publishAllowed && check.valid && (kind === "queue" || exchangeChosen) && !publishing
  const targetLabel = kind === "queue" ? (queue ?? "") : exchangeName === "" ? RMQ_DEFAULT_EXCHANGE_LABEL : exchangeName

  const publish = async () => {
    setConfirming(false)
    setPublishing(true)
    setPublishError(null)
    setResult(null)
    try {
      const payload =
        kind === "queue"
          ? { vhost, queue: queue ?? "", payload: body }
          : { vhost, exchange: exchangeName, routingKey: routingKey.trim(), payload: body }
      setResult(await publishRabbitMq(connId, payload))
    } catch (e) {
      setPublishError(message(e))
    } finally {
      setPublishing(false)
    }
  }

  return (
    <section aria-label="Publish" className="space-y-2">
      <p className="font-medium">Publish a JSON message</p>
      {publishAllowed ? null : (
        <p className="text-xs text-muted-foreground">
          Publishing is off for this connection. Enable “Allow publish” in the connection settings first.
        </p>
      )}
      <div className="flex flex-wrap items-end gap-2">
        {exchangeOnly ? null : (
          <Select value={target} onValueChange={(v) => setTarget(v === "exchange" ? "exchange" : "queue")} disabled={!publishAllowed}>
            <SelectTrigger className="w-40" aria-label="Publish target"><SelectValue /></SelectTrigger>
            <SelectContent>
              <SelectItem value="queue">This queue</SelectItem>
              <SelectItem value="exchange">An exchange</SelectItem>
            </SelectContent>
          </Select>
        )}
        {kind === "exchange" && !exchangeOnly ? (
          <Select
            value={chosenExchange === null ? undefined : chosenExchange === "" ? DEFAULT_EXCHANGE_VALUE : chosenExchange}
            onValueChange={(v) => setChosenExchange(v === DEFAULT_EXCHANGE_VALUE ? "" : v)}
            disabled={!publishAllowed}
          >
            <SelectTrigger className="w-56" aria-label="Exchange"><SelectValue placeholder="Exchange" /></SelectTrigger>
            <SelectContent>
              {exchanges.map((e) => (
                <SelectItem key={e.name || DEFAULT_EXCHANGE_VALUE} value={e.name === "" ? DEFAULT_EXCHANGE_VALUE : e.name}>
                  {e.name === "" ? RMQ_DEFAULT_EXCHANGE_LABEL : e.name} · {e.type}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        ) : null}
        {kind === "exchange" ? (
          <Input className="w-56" placeholder="Routing key" value={routingKey} onChange={(e) => setRoutingKey(e.target.value)} disabled={!publishAllowed} aria-label="Routing key" />
        ) : null}
      </div>
      <RabbitMqJsonEditor value={body} onChange={setBody} dark={resolvedTheme === "dark"} />
      {body.trim() !== "" && !check.valid ? (
        <p role="alert" className="text-xs text-destructive">Invalid JSON: {check.message}</p>
      ) : null}
      <div className="flex items-center gap-2">
        <Button size="sm" onClick={() => setConfirming(true)} disabled={!canPublish}>
          {publishing ? "Publishing…" : "Publish…"}
        </Button>
      </div>
      {publishError ? <p role="alert" className="text-destructive">{publishError}</p> : null}
      {result ? (
        <p role="status" className={result.routed ? "text-sm" : "text-sm text-amber-600 dark:text-amber-400"}>
          {publishResultText(result)}
        </p>
      ) : null}

      <AlertDialog open={confirming} onOpenChange={(open) => { if (!open) setConfirming(false) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Publish this message?</AlertDialogTitle>
            <AlertDialogDescription>
              Connection <span className="font-mono">{connName}</span>, vhost <span className="font-mono">{vhost}</span>,{" "}
              {publishTargetLabel(kind, targetLabel)}
              {kind === "exchange" && routingKey.trim() ? <> with routing key <span className="font-mono">{routingKey.trim()}</span></> : null}.
              The message is sent once and cannot be recalled.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction onClick={(e) => { e.preventDefault(); void publish() }}>Publish</AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}
