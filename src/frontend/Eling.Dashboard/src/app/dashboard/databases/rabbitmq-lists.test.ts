import { describe, it, expect } from "vitest"

import {
  RMQ_DEFAULT_EXCHANGE_LABEL,
  RMQ_LIST_PAGE,
  buildRmqTree,
  filterRmqByName,
  flattenRmqTree,
  rmqVhostTabKey,
  sortRmqByName,
} from "./rabbitmq-browser"
import { isRabbitMqVhostTab, sanitizePersistedTab, tabKey } from "./db-tabs"
import { RMQ_DEFAULT_VIEW, updateRmqSection } from "./rabbitmq-view"

describe("filterRmqByName", () => {
  const rows = [{ name: "orders" }, { name: "Billing.Events" }, { name: "audit" }]

  it("keeps every row for an empty or blank query", () => {
    expect(filterRmqByName(rows, "")).toHaveLength(3)
    expect(filterRmqByName(rows, "   ")).toHaveLength(3)
  })

  it("matches a substring of the name, ignoring case and surrounding spaces", () => {
    expect(filterRmqByName(rows, " billing ").map((r) => r.name)).toEqual(["Billing.Events"])
    expect(filterRmqByName(rows, "ORD").map((r) => r.name)).toEqual(["orders"])
  })

  it("answers an empty list for no match", () => {
    expect(filterRmqByName(rows, "nope")).toEqual([])
  })
})

describe("sortRmqByName", () => {
  it("sorts a copy by name and leaves the input alone", () => {
    const rows = [{ name: "b" }, { name: "a" }, { name: "c" }]
    expect(sortRmqByName(rows).map((r) => r.name)).toEqual(["a", "b", "c"])
    expect(rows.map((r) => r.name)).toEqual(["b", "a", "c"])
  })
})

describe("buildRmqTree", () => {
  it("groups dotted names under their first segment and keeps undotted names at the root", () => {
    const tree = buildRmqTree([{ name: "amq.topic" }, { name: "amq.direct" }, { name: "orders" }])

    expect(tree.map((n) => [n.segment, n.count, n.item === null])).toEqual([
      ["amq", 2, true],
      ["orders", 1, false],
    ])
    expect(tree[0].children.map((n) => n.prefix)).toEqual(["amq.direct", "amq.topic"])
  })

  it("keeps a name that is both a row and a prefix as both", () => {
    const tree = buildRmqTree([{ name: "billing" }, { name: "billing.dead" }])

    expect(tree).toHaveLength(1)
    expect(tree[0].item?.name).toBe("billing")
    expect(tree[0].count).toBe(2)
    expect(tree[0].children.map((n) => n.item?.name)).toEqual(["billing.dead"])
  })

  it("puts the default exchange, whose name is empty, at the root", () => {
    const tree = buildRmqTree([{ name: "" }, { name: "amq.topic" }])
    expect(tree.find((n) => n.segment === "")?.item?.name).toBe("")
  })
})

describe("flattenRmqTree", () => {
  it("draws a leaf row before its folder row, and children only under an open folder", () => {
    const tree = buildRmqTree([{ name: "billing" }, { name: "billing.dead" }, { name: "orders" }])

    const closed = flattenRmqTree(tree, () => false)
    expect(closed.map((r) => r.key)).toEqual(["l:billing", "f:billing", "l:orders"])

    const open = flattenRmqTree(tree, (prefix) => prefix === "billing")
    expect(open.map((r) => [r.kind, r.depth])).toEqual([
      ["leaf", 0],
      ["folder", 0],
      ["leaf", 1],
      ["leaf", 0],
    ])
  })
})

describe("RabbitMQ vhost tab identity", () => {
  it("keys a vhost tab by connection and vhost", () => {
    expect(rmqVhostTabKey("c1", "/")).toBe("rmq-vhost:c1:/")
    expect(tabKey({ connId: "c1", table: "/", kind: "rabbitmq-vhost", rmqVhost: "/" })).toBe("rmq-vhost:c1:/")
  })

  it("recognises only the vhost kind as a RabbitMQ tab", () => {
    expect(isRabbitMqVhostTab({ kind: "rabbitmq-vhost" })).toBe(true)
    expect(isRabbitMqVhostTab({ kind: "redis" })).toBe(false)
    expect(isRabbitMqVhostTab(null)).toBe(false)
  })

  it("restores a vhost tab from persisted state", () => {
    expect(sanitizePersistedTab({ connId: "c1", table: "/", kind: "rabbitmq-vhost", rmqVhost: "/" })).toMatchObject({
      connId: "c1",
      table: "/",
      kind: "rabbitmq-vhost",
      rmqVhost: "/",
    })
  })

  it("drops saved queue and exchange tabs from older builds instead of restoring them as SQL tables", () => {
    expect(sanitizePersistedTab({ connId: "c1", table: "orders", kind: "rabbitmq-queue", rmqVhost: "/" })).toBeNull()
    expect(
      sanitizePersistedTab({ connId: "c1", table: RMQ_DEFAULT_EXCHANGE_LABEL, kind: "rabbitmq-exchange", rmqVhost: "/", rmqExchange: "" }),
    ).toBeNull()
  })

  it("keeps the page size the list uses", () => {
    expect(RMQ_LIST_PAGE).toBe(200)
  })
})

describe("RabbitMQ vhost view state", () => {
  it("starts on Exchanges with nothing open in either sub-tab", () => {
    expect(RMQ_DEFAULT_VIEW.section).toBe("exchanges")
    expect(RMQ_DEFAULT_VIEW.queues).toEqual({ query: "", limit: RMQ_LIST_PAGE, expanded: [], selected: null })
  })

  it("changes one sub-tab and leaves the other and the open sub-tab as they were", () => {
    const view = updateRmqSection(RMQ_DEFAULT_VIEW, "queues", { query: "bill", selected: "billing.live" })

    expect(view.section).toBe("exchanges")
    expect(view.queues.query).toBe("bill")
    expect(view.queues.selected).toBe("billing.live")
    expect(view.exchanges).toEqual(RMQ_DEFAULT_VIEW.exchanges)
    expect(RMQ_DEFAULT_VIEW.queues.query).toBe("")
  })
})
