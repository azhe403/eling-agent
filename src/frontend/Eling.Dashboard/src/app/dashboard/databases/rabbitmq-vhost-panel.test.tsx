import { describe, it, expect, vi, beforeEach, afterEach } from "vitest"
import { useState } from "react"
import { fireEvent, render, screen, cleanup, waitFor, within } from "@testing-library/react"

import { RabbitMqVhostPanel, type RabbitMqVhostPanelProps } from "./components/rabbitmq/RabbitMqVhostPanel"
import { RMQ_DEFAULT_VIEW, type RmqVhostView } from "./rabbitmq-view"
import * as rmqClient from "./rabbitmq-client"
import { RMQ_DEFAULT_EXCHANGE_LABEL, RMQ_LIST_PAGE } from "./rabbitmq-browser"
import { RMQ_TREE_WIDTH, RMQ_TREE_WIDTH_KEY } from "./components/rabbitmq/RmqSplitter"
import type { RabbitMqExchange, RabbitMqQueue, RabbitMqQueueDetail } from "./types"

vi.mock("./rabbitmq-client", () => ({
  fetchRabbitMqQueue: vi.fn(),
  peekRabbitMq: vi.fn(),
  publishRabbitMq: vi.fn(),
}))

const queue = (name: string, overrides: Partial<RabbitMqQueue> = {}): RabbitMqQueue => ({
  vhost: "/",
  name,
  type: "classic",
  state: "running",
  durable: true,
  autoDelete: false,
  messages: 0,
  messagesReady: 0,
  messagesUnacknowledged: 0,
  consumers: 0,
  ...overrides,
})

const exchange = (name: string, type = "direct"): RabbitMqExchange => ({
  vhost: "/",
  name,
  type,
  durable: true,
  autoDelete: false,
  internal: false,
})

const queueDetail = (name: string): RabbitMqQueueDetail => ({
  queue: queue(name, { messages: 7, messagesReady: 7 }),
  arguments: {},
  bindings: [],
})

const queues = [
  queue("orders", { messagesReady: 5, messagesUnacknowledged: 2, consumers: 3 }),
  queue("billing.dead", { messagesReady: 0, consumers: 1 }),
  queue("billing.live", { messagesReady: 4, consumers: 2 }),
]
const exchanges = [exchange("amq.topic", "topic"), exchange("amq.direct"), exchange("", "direct")]



/** Holds the view the way the page does, so a test can unmount the panel and mount it again on the same store. */
type Store = { view: RmqVhostView }
type HarnessProps = Omit<RabbitMqVhostPanelProps, "view" | "onViewChange"> & { store: Store }

function Harness({ initial, onSave, ...props }: Omit<HarnessProps, "store"> & { initial: RmqVhostView; onSave: (view: RmqVhostView) => void }) {
  const [view, setView] = useState<RmqVhostView>(initial)
  return (
    <RabbitMqVhostPanel
      {...props}
      view={view}
      onViewChange={(next) => {
        onSave(next)
        setView(next)
      }}
    />
  )
}

const renderVhost = (overrides: Partial<HarnessProps> = {}, store: Store = { view: RMQ_DEFAULT_VIEW }) => {
  render(
    <Harness
      initial={store.view}
      onSave={(next) => {
        store.view = next
      }}
      connId="c1"

      connName="broker"
      vhost="/"
      queues={queues}
      exchanges={exchanges}
      publishAllowed={false}
      {...overrides}
    />,
  )
  return store
}

const openQueues = () =>
 fireEvent.click(screen.getByRole("tab", { name: /Queues \(\d+\)/ }))

const stubWidth = (wide: boolean) => {
  vi.stubGlobal("matchMedia", (query: string) => ({
    matches: wide,
    media: query,
    addEventListener: vi.fn(),
    removeEventListener: vi.fn(),
  }))
}

beforeEach(() => {
  stubWidth(false)
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
  vi.unstubAllGlobals()
  localStorage.clear()
})

describe("RabbitMqVhostPanel", () => {
  it("opens on Exchanges, which is listed before Queues", () => {
    renderVhost()

    const tabs = within(screen.getByRole("tablist", { name: "Vhost contents" })).getAllByRole("tab")
    expect(tabs.map((tab) => tab.textContent)).toEqual(["Exchanges (3)", "Queues (3)"])
    expect(tabs[0].getAttribute("aria-selected")).toBe("true")
    expect(screen.getByRole("list", { name: "Exchanges" })).toBeTruthy()
    expect(screen.queryByRole("list", { name: "Queues" })).toBeNull()
  })

  it("groups exchanges by their dotted prefix, with a count, and names the default exchange", () => {
    renderVhost()

    const group = screen.getByRole("button", { name: /amq\s*2/ })
    expect(group.getAttribute("aria-expanded")).toBe("false")
    expect(screen.queryByRole("button", { name: /topic/ })).toBeNull()

    fireEvent.click(group)
    expect(group.getAttribute("aria-expanded")).toBe("true")
    expect(screen.getByRole("button", { name: /topic/ })).toBeTruthy()
    expect(screen.getByRole("button", { name: new RegExp(RMQ_DEFAULT_EXCHANGE_LABEL.replace(/[()]/g, "\\$&")) })).toBeTruthy()
  })

  it("shows queue counters on leaf rows and a name that is both a row and a prefix as both", () => {
    renderVhost()
    openQueues()

    expect(screen.getByRole("button", { name: /orders.*ready 5.*unacked 2.*consumers 3/ })).toBeTruthy()
    // billing is a group of two and carries no row of its own here.
    expect(screen.getByRole("button", { name: /billing\s*2/ })).toBeTruthy()
  })

  it("keeps a name that is both a row and a prefix as both rows", () => {
    renderVhost({ queues: [queue("billing"), queue("billing.dead")] })
    openQueues()

    const rows = within(screen.getByRole("list", { name: "Queues" })).getAllByRole("button")
    expect(rows.map((r) => r.getAttribute("aria-expanded") ?? "leaf")).toEqual(["leaf", "false"])
  })

  it("opens a queue's detail beside the tree and closes it again", async () => {
    vi.mocked(rmqClient.fetchRabbitMqQueue).mockResolvedValue(queueDetail("orders"))
    renderVhost()
    openQueues()

    fireEvent.click(screen.getByRole("button", { name: /orders.*ready 5/ }))
    expect(await screen.findByRole("region", { name: "Queue detail" })).toBeTruthy()
    expect(rmqClient.fetchRabbitMqQueue).toHaveBeenCalledWith("c1", "/", "orders")

    fireEvent.click(screen.getByRole("button", { name: "Close detail" }))
    expect(screen.queryByRole("region", { name: "Queue detail" })).toBeNull()
  })

  it("opens an exchange's detail with its publish target chosen", async () => {
    renderVhost()
    fireEvent.click(screen.getByRole("button", { name: /amq\s*2/ }))
    fireEvent.click(screen.getByRole("button", { name: /topic/ }))

    expect(screen.getByRole("region", { name: "Exchange detail" })).toBeTruthy()
    expect(screen.getByText("amq.topic")).toBeTruthy()
  })

  it("filters by name and shows the matches with their groups open", () => {
    renderVhost()
    openQueues()
    fireEvent.change(screen.getByRole("textbox", { name: "Search queues" }), { target: { value: "LIVE" } })

    const list = screen.getByRole("list", { name: "Queues" })
    expect(within(list).getAllByRole("button")).toHaveLength(2)
    expect(within(list).getByRole("button", { name: /live/ })).toBeTruthy()
    expect(within(list).queryByRole("button", { name: /dead/ })).toBeNull()
    expect(screen.getByRole("status").textContent).toBe("Showing 1 matching queues.")
  })

  it("draws the first page of a long list and adds the rest on request", () => {
    const many = Array.from({ length: RMQ_LIST_PAGE + 250 }, (_, i) => queue(`q-${String(i).padStart(4, "0")}`))
    renderVhost({ queues: many })
    openQueues()

    expect(within(screen.getByRole("list", { name: "Queues" })).getAllByRole("button")).toHaveLength(RMQ_LIST_PAGE)
    fireEvent.click(screen.getByRole("button", { name: `Show ${RMQ_LIST_PAGE} more rows (250 left)` }))
    expect(within(screen.getByRole("list", { name: "Queues" })).getAllByRole("button")).toHaveLength(RMQ_LIST_PAGE * 2)
  })

  it("says the queues are loading until the vhost's lists arrive", () => {
    renderVhost({ queues: undefined })
    fireEvent.click(screen.getByRole("tab", { name: "Queues" }))

    expect(screen.getByRole("status").textContent).toBe("Loading queues.")
  })
})

describe("RabbitMqVhostPanel publish from an exchange", () => {
  it("keeps publish disabled when the connection does not grant it", () => {
    renderVhost({ publishAllowed: false })
    fireEvent.click(screen.getByRole("button", { name: /amq\s*2/ }))
    fireEvent.click(screen.getByRole("button", { name: /topic/ }))

    expect((screen.getByRole("button", { name: "Publish…" }) as HTMLButtonElement).disabled).toBe(true)
  })

  it("publishes to the exchange it was opened for", async () => {
    vi.mocked(rmqClient.publishRabbitMq).mockResolvedValue({ vhost: "/", targetKind: "exchange", target: "amq.topic", routed: true })
    renderVhost({ publishAllowed: true })
    fireEvent.click(screen.getByRole("button", { name: /amq\s*2/ }))
    fireEvent.click(screen.getByRole("button", { name: /topic/ }))

    fireEvent.click(screen.getByRole("button", { name: "Publish…" }))
    fireEvent.click(await screen.findByRole("button", { name: "Publish" }))
    await waitFor(() =>
      expect(rmqClient.publishRabbitMq).toHaveBeenCalledWith("c1", {
        vhost: "/",
        exchange: "amq.topic",
        routingKey: "",
        payload: "{\n  \n}",
      }),
    )
  })
})

describe("RabbitMqVhostPanel divider", () => {
  const openFirstQueueDetail = () => {
    vi.mocked(rmqClient.fetchRabbitMqQueue).mockResolvedValue(queueDetail("orders"))
    renderVhost()
    fireEvent.click(screen.getByRole("tab", { name: /Queues \(\d+\)/ }))
    fireEvent.click(screen.getByRole("button", { name: /orders.*ready 5/ }))
  }

  it("puts a divider between the tree and the detail on wide screens", () => {
    stubWidth(true)
    openFirstQueueDetail()

    expect(screen.getByRole("separator").getAttribute("aria-valuenow")).toBe(String(RMQ_TREE_WIDTH.initial))
  })

  it("has no divider when the detail is stacked on narrow screens", async () => {
    stubWidth(false)
    openFirstQueueDetail()

    expect(screen.queryByRole("separator")).toBeNull()
    expect(await screen.findByRole("region", { name: "Queue detail" })).toBeTruthy()
  })

  it("remembers a dragged width across reloads and resets on double-click", () => {
    stubWidth(true)
    openFirstQueueDetail()
    const separator = screen.getByRole("separator")

    fireEvent.keyDown(separator, { key: "ArrowRight" })
    expect(separator.getAttribute("aria-valuenow")).toBe(String(RMQ_TREE_WIDTH.initial + 16))
    expect(localStorage.getItem(RMQ_TREE_WIDTH_KEY)).toBe(String(RMQ_TREE_WIDTH.initial + 16))

    fireEvent.doubleClick(separator)
    expect(screen.getByRole("separator").getAttribute("aria-valuenow")).toBe(String(RMQ_TREE_WIDTH.initial))
    expect(localStorage.getItem(RMQ_TREE_WIDTH_KEY)).toBeNull()
  })

  it("applies a width remembered by an earlier visit", () => {
    localStorage.setItem(RMQ_TREE_WIDTH_KEY, "300")
    stubWidth(true)
    openFirstQueueDetail()

    expect(screen.getByRole("separator").getAttribute("aria-valuenow")).toBe("300")
  })
})

describe("RabbitMqVhostPanel keeps its view", () => {
  const searchBox = (name: "Search queues" | "Search exchanges") => screen.getByRole("textbox", { name }) as HTMLInputElement

  it("keeps each sub-tab's search text when switching sub-tabs and back", () => {
    renderVhost()
    openQueues()
    fireEvent.change(searchBox("Search queues"), { target: { value: "bill" } })

    fireEvent.click(screen.getByRole("tab", { name: /Exchanges \(\d+\)/ }))
    expect(searchBox("Search exchanges").value).toBe("")
    fireEvent.click(screen.getByRole("tab", { name: /Queues \(\d+\)/ }))

    expect(searchBox("Search queues").value).toBe("bill")
    expect(within(screen.getByRole("list", { name: "Queues" })).queryByRole("button", { name: /orders/ })).toBeNull()
  })

  it("keeps each sub-tab's open groups", () => {
    renderVhost()
    const amq = screen.getByRole("button", { name: /amq\s*2/ })
    fireEvent.click(amq)
    expect(amq.getAttribute("aria-expanded")).toBe("true")

    openQueues()
    fireEvent.click(screen.getByRole("tab", { name: /Exchanges \(\d+\)/ }))
    expect(screen.getByRole("button", { name: /amq\s*2/ }).getAttribute("aria-expanded")).toBe("true")
  })

  it("keeps the queue picked before switching sub-tabs, and shows its detail again on the way back", async () => {
    vi.mocked(rmqClient.fetchRabbitMqQueue).mockResolvedValue(queueDetail("orders"))
    renderVhost()
    openQueues()
    fireEvent.click(screen.getByRole("button", { name: /orders.*ready 5/ }))
    expect(await screen.findByRole("region", { name: "Queue detail" })).toBeTruthy()

    fireEvent.click(screen.getByRole("tab", { name: /Exchanges \(\d+\)/ }))
    fireEvent.click(screen.getByRole("tab", { name: /Queues \(\d+\)/ }))

    expect(await screen.findByRole("region", { name: "Queue detail" })).toBeTruthy()
    expect(screen.getByRole("button", { name: /orders.*ready 5/ }).getAttribute("aria-pressed")).toBe("true")
  })

  it("keeps the view when the panel unmounts and mounts again on the same tab", () => {
    const store = renderVhost()
    openQueues()
    fireEvent.change(searchBox("Search queues"), { target: { value: "live" } })
    cleanup()

    renderVhost({}, store)

    expect(screen.getByRole("tab", { name: /Queues \(\d+\)/ }).getAttribute("aria-selected")).toBe("true")
    expect(searchBox("Search queues").value).toBe("live")
  })

  it("keeps the page size each sub-tab reached with Show more", () => {
    const many = Array.from({ length: RMQ_LIST_PAGE + 50 }, (_, i) => queue(`q-${String(i).padStart(4, "0")}`))
    renderVhost({ queues: many })
    openQueues()
    fireEvent.click(screen.getByRole("button", { name: /Show \d+ more rows/ }))

    fireEvent.click(screen.getByRole("tab", { name: /Exchanges \(\d+\)/ }))
    fireEvent.click(screen.getByRole("tab", { name: /Queues \(\d+\)/ }))

    expect(within(screen.getByRole("list", { name: "Queues" })).getAllByRole("button")).toHaveLength(RMQ_LIST_PAGE + 50)
  })
})
