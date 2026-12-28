"use client"

import { Badge } from "@/components/ui/badge"
import type { RabbitMqExchange } from "@/app/dashboard/databases/types"
import { RMQ_DEFAULT_EXCHANGE_LABEL } from "@/app/dashboard/databases/rabbitmq-browser"
import { RabbitMqPublishSection } from "./RabbitMqPublishSection"

export interface RabbitMqExchangePanelProps {
  connId: string
  connName: string
  vhost: string
  /** The exchange name; the default exchange is "". */
  exchange: string
  /** The exchange's row from the vhost list, when it is still there. */
  info: RabbitMqExchange | undefined
  /** True when the connection grants publish and is not read-only. */
  publishAllowed: boolean
  /** The exchanges of this vhost. */
  exchanges: RabbitMqExchange[]
}

/**
 * One exchange of a RabbitMQ vhost: its type and flags, and a publish form
 * with this exchange already chosen as the target.
 */
export function RabbitMqExchangePanel({ connId, connName, vhost, exchange, info, publishAllowed, exchanges }: RabbitMqExchangePanelProps) {
  const label = exchange === "" ? RMQ_DEFAULT_EXCHANGE_LABEL : exchange
  return (
    <div className="flex h-full min-h-0 flex-col gap-4 overflow-auto p-3 text-sm">
      <header className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{label}</span>
        <Badge variant="outline">{connName}</Badge>
        <Badge variant="outline">vhost {vhost}</Badge>
      </header>

      {info ? (
        <section aria-label="Exchange detail" className="flex flex-wrap gap-2">
          <Badge variant="secondary">{info.type}</Badge>
          <Badge variant="secondary">{info.durable ? "durable" : "transient"}</Badge>
          {info.autoDelete ? <Badge variant="secondary">auto-delete</Badge> : null}
          {info.internal ? <Badge variant="secondary">internal</Badge> : null}
        </section>
      ) : (
        <p className="text-xs text-muted-foreground">This exchange is not in the vhost list any more.</p>
      )}

      <RabbitMqPublishSection
        connId={connId}
        connName={connName}
        vhost={vhost}
        publishAllowed={publishAllowed}
        exchanges={exchanges}
        exchange={exchange}
      />
    </div>
  )
}
