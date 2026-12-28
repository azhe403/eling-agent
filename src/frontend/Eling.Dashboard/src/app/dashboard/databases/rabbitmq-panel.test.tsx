import { describe, it, expect, vi, afterEach } from "vitest"
import { render, screen, cleanup } from "@testing-library/react"

import { RabbitMqQueuePanel } from "./components/rabbitmq/RabbitMqQueuePanel"
import * as rmqClient from "./rabbitmq-client"
import { RMQ_PEEK_NOTE } from "./rabbitmq-browser"
import type { RabbitMqQueueDetail } from "./types"

vi.mock("./rabbitmq-client", () => ({
  fetchRabbitMqQueue: vi.fn(),
  peekRabbitMq: vi.fn(),
  publishRabbitMq: vi.fn(),
}))

const detail: RabbitMqQueueDetail = {
  queue: {
    vhost: "/",
    name: "orders",
    type: "classic",
    state: "running",
    durable: true,
    autoDelete: false,
    messages: 42,
    messagesReady: 40,
    messagesUnacknowledged: 2,
    consumers: 3,
  },
  arguments: { "x-max-length": 100 },
  bindings: [{ source: "", destinationType: "queue", destination: "orders", routingKey: "orders" }],
}

const renderPanel = (publishAllowed: boolean) =>
  render(
    <RabbitMqQueuePanel
      connId="c1"
      connName="broker"
      vhost="/"
      queue="orders"
      publishAllowed={publishAllowed}
      exchanges={[]}
    />,
  )

describe("RabbitMqQueuePanel", () => {
  afterEach(() => {
    cleanup()
    vi.clearAllMocks()
  })

  it("shows the queue counters and the peek requeue note", async () => {
    vi.mocked(rmqClient.fetchRabbitMqQueue).mockResolvedValue(detail)
    renderPanel(false)

    expect(await screen.findByText("42")).toBeTruthy()
    expect(screen.getByText("Consumers")).toBeTruthy()
    expect(screen.getByText(RMQ_PEEK_NOTE)).toBeTruthy()
    expect(screen.getByText(/x-max-length/)).toBeTruthy()
  })

  it("explains that publishing is off and never mounts the publish button as enabled", async () => {
    vi.mocked(rmqClient.fetchRabbitMqQueue).mockResolvedValue(detail)
    renderPanel(false)

    expect(await screen.findByText(/Publishing is off for this connection/)).toBeTruthy()
    const publish = screen.getByRole("button", { name: "Publish…" }) as HTMLButtonElement
    expect(publish.disabled).toBe(true)
  })
})
