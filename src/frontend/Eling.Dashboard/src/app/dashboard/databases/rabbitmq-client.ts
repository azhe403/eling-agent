/**
 * The RabbitMQ read and publish client of the dashboard. One fetcher per route
 * under /api/databases/{id}/rmq/. Peek always requeues on the backend, and
 * there is no purge, delete or declare fetcher here.
 */

import { API } from "./utils/connection-helpers"
import { apiFetch } from "@/lib/api"
import type {
  RabbitMqExchange,
  RabbitMqPeekedMessage,
  RabbitMqPublishResult,
  RabbitMqQueue,
  RabbitMqQueueDetail,
  RabbitMqVhost,
} from "./types"

const rmqPath = (connId: string, route: string) => `${API}/${connId}/rmq/${route}`

export const fetchRabbitMqVhosts = (connId: string): Promise<RabbitMqVhost[]> =>
  apiFetch<RabbitMqVhost[]>(rmqPath(connId, "vhosts"))

export const fetchRabbitMqQueues = (connId: string, vhost: string): Promise<RabbitMqQueue[]> =>
  apiFetch<RabbitMqQueue[]>(`${rmqPath(connId, "queues")}?${new URLSearchParams({ vhost }).toString()}`)

export const fetchRabbitMqExchanges = (connId: string, vhost: string): Promise<RabbitMqExchange[]> =>
  apiFetch<RabbitMqExchange[]>(`${rmqPath(connId, "exchanges")}?${new URLSearchParams({ vhost }).toString()}`)

export const fetchRabbitMqQueue = (connId: string, vhost: string, name: string): Promise<RabbitMqQueueDetail> =>
  apiFetch<RabbitMqQueueDetail>(
    `${rmqPath(connId, "queue")}?${new URLSearchParams({ vhost, name }).toString()}`,
  )

export const peekRabbitMq = (
  connId: string,
  body: { vhost: string; queue: string; count: number; maxPayloadBytes: number },
): Promise<RabbitMqPeekedMessage[]> =>
  apiFetch<RabbitMqPeekedMessage[]>(rmqPath(connId, "peek"), {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  })

export const publishRabbitMq = (
  connId: string,
  body: { vhost: string; queue?: string; exchange?: string; routingKey?: string; payload: string },
): Promise<RabbitMqPublishResult> =>
  apiFetch<RabbitMqPublishResult>(rmqPath(connId, "publish"), {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  })
