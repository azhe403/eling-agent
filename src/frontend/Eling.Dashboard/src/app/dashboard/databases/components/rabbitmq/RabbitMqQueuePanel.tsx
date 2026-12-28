"use client"

import { useCallback, useEffect, useState } from "react"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import type {
  RabbitMqExchange,
  RabbitMqPeekedMessage,
  RabbitMqQueueDetail,
} from "@/app/dashboard/databases/types"
import { fetchRabbitMqQueue, peekRabbitMq } from "@/app/dashboard/databases/rabbitmq-client"
import {
  RMQ_DEFAULT_PEEK_BYTES,
  RMQ_DEFAULT_PEEK_COUNT,
  RMQ_MAX_PEEK_BYTES,
  RMQ_MAX_PEEK_COUNT,
  RMQ_PEEK_NOTE,
} from "@/app/dashboard/databases/rabbitmq-browser"
import { RabbitMqPublishSection } from "./RabbitMqPublishSection"

export interface RabbitMqQueuePanelProps {
  connId: string
  connName: string
  vhost: string
  queue: string
  /** True when the connection grants publish and is not read-only. */
  publishAllowed: boolean
  /** The exchanges of this vhost, for the exchange publish target. */
  exchanges: RabbitMqExchange[]
}

const message = (e: unknown): string => (e instanceof Error ? e.message : String(e))

/**
 * One queue of a RabbitMQ connection: its counts, consumers, arguments and
 * bindings, a peek of its messages, and a publish form that only appears for a
 * connection with publish permission. The parent keys this panel by queue, so
 * its state never outlives the queue it shows.
 */
export function RabbitMqQueuePanel({ connId, connName, vhost, queue, publishAllowed, exchanges }: RabbitMqQueuePanelProps) {
  const [detail, setDetail] = useState<RabbitMqQueueDetail | null>(null)
  const [detailError, setDetailError] = useState<string | null>(null)
  const [messages, setMessages] = useState<RabbitMqPeekedMessage[] | null>(null)
  const [peekCount, setPeekCount] = useState(String(RMQ_DEFAULT_PEEK_COUNT))
  const [peekBytes, setPeekBytes] = useState(String(RMQ_DEFAULT_PEEK_BYTES))
  const [peekError, setPeekError] = useState<string | null>(null)
  const [peeking, setPeeking] = useState(false)

  const loadDetail = useCallback(async () => {
    setDetailError(null)
    try {
      setDetail(await fetchRabbitMqQueue(connId, vhost, queue))
    } catch (e) {
      setDetail(null)
      setDetailError(message(e))
    }
  }, [connId, vhost, queue])

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading the queue detail is the effect's job.
    void loadDetail()
  }, [loadDetail])

  const peek = async () => {
    const count = Number(peekCount)
    const bytes = Number(peekBytes)
    if (!Number.isInteger(count) || count < 1 || count > RMQ_MAX_PEEK_COUNT) {
      setPeekError(`Count must be a whole number from 1 to ${RMQ_MAX_PEEK_COUNT}.`)
      return
    }
    if (!Number.isInteger(bytes) || bytes < 1 || bytes > RMQ_MAX_PEEK_BYTES) {
      setPeekError(`Payload cap must be a whole number of bytes from 1 to ${RMQ_MAX_PEEK_BYTES}.`)
      return
    }
    setPeeking(true)
    setPeekError(null)
    try {
      setMessages(await peekRabbitMq(connId, { vhost, queue, count, maxPayloadBytes: bytes }))
      void loadDetail()
    } catch (e) {
      setPeekError(message(e))
    } finally {
      setPeeking(false)
    }
  }

  const q = detail?.queue

  return (
    <div className="flex h-full min-h-0 flex-col gap-4 overflow-auto p-3 text-sm">
      <header className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{queue}</span>
        <Badge variant="outline">{connName}</Badge>
        <Badge variant="outline">vhost {vhost}</Badge>
        <Button size="sm" variant="ghost" onClick={() => void loadDetail()}>Refresh</Button>
      </header>

      {detailError ? <p role="alert" className="text-destructive">{detailError}</p> : null}

      {q ? (
        <section aria-label="Queue detail" className="space-y-2">
          <dl className="grid grid-cols-2 gap-x-6 gap-y-1 sm:grid-cols-4">
            <div><dt className="text-xs text-muted-foreground">Messages</dt><dd className="tabular-nums">{q.messages}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Ready</dt><dd className="tabular-nums">{q.messagesReady}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Unacknowledged</dt><dd className="tabular-nums">{q.messagesUnacknowledged}</dd></div>
            <div><dt className="text-xs text-muted-foreground">Consumers</dt><dd className="tabular-nums">{q.consumers}</dd></div>
          </dl>
          <div className="flex flex-wrap gap-2">
            {q.type ? <Badge variant="secondary">{q.type}</Badge> : null}
            {q.state ? <Badge variant="secondary">{q.state}</Badge> : null}
            <Badge variant="secondary">{q.durable ? "durable" : "transient"}</Badge>
            {q.autoDelete ? <Badge variant="secondary">auto-delete</Badge> : null}
          </div>
          <div>
            <p className="text-xs font-medium text-muted-foreground">Arguments</p>
            <pre className="max-h-40 overflow-auto rounded bg-muted p-2 text-xs">
              {JSON.stringify(detail?.arguments ?? {}, null, 2)}
            </pre>
          </div>
          <div>
            <p className="text-xs font-medium text-muted-foreground">Bindings</p>
            {detail && detail.bindings.length > 0 ? (
              <ul className="space-y-0.5 text-xs">
                {detail.bindings.map((b, i) => (
                  <li key={`${b.source}-${b.routingKey}-${i}`} className="font-mono">
                    {b.source === "" ? "(default exchange)" : b.source} → {b.destinationType} {b.destination}
                    {b.routingKey ? ` · key ${b.routingKey}` : ""}
                  </li>
                ))}
              </ul>
            ) : (
              <p className="text-xs text-muted-foreground">No bindings.</p>
            )}
          </div>
        </section>
      ) : null}

      <section aria-label="Peek" className="space-y-2">
        <p className="font-medium">Peek messages</p>
        <div className="flex flex-wrap items-end gap-2">
          <label className="flex flex-col gap-1 text-xs">
            Count (1–{RMQ_MAX_PEEK_COUNT})
            <Input className="w-24" inputMode="numeric" value={peekCount} onChange={(e) => setPeekCount(e.target.value)} aria-label="Peek count" />
          </label>
          <label className="flex flex-col gap-1 text-xs">
            Payload cap, bytes
            <Input className="w-28" inputMode="numeric" value={peekBytes} onChange={(e) => setPeekBytes(e.target.value)} aria-label="Payload cap" />
          </label>
          <Button size="sm" onClick={() => void peek()} disabled={peeking}>
            {peeking ? "Peeking…" : "Peek"}
          </Button>
        </div>
        <p className="text-xs text-muted-foreground">{RMQ_PEEK_NOTE}</p>
        {peekError ? <p role="alert" className="text-destructive">{peekError}</p> : null}
        {messages ? (
          messages.length === 0 ? (
            <p className="text-xs text-muted-foreground">The queue returned no messages.</p>
          ) : (
            <ul className="space-y-2">
              {messages.map((m, i) => (
                <li key={i} className="rounded border p-2">
                  <div className="mb-1 flex flex-wrap gap-2 text-xs text-muted-foreground">
                    <span>exchange {m.exchange === "" ? "(default)" : m.exchange}</span>
                    <span>key {m.routingKey}</span>
                    {m.redelivered ? <Badge variant="secondary">redelivered</Badge> : null}
                    <span>{m.payloadBytes} bytes</span>
                    {m.payloadTruncated ? <Badge variant="outline">payload cut at cap</Badge> : null}
                  </div>
                  <pre className="max-h-48 overflow-auto whitespace-pre-wrap break-all text-xs">{m.payload}</pre>
                </li>
              ))}
            </ul>
          )
        ) : null}
      </section>

      <RabbitMqPublishSection
        connId={connId}
        connName={connName}
        vhost={vhost}
        publishAllowed={publishAllowed}
        exchanges={exchanges}
        queue={queue}
      />
    </div>
  )
}
