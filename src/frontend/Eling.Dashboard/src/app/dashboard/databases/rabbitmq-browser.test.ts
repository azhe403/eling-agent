import { describe, it, expect } from "vitest"
import {
  RMQ_MAX_PEEK_BYTES,
  RMQ_MAX_PEEK_COUNT,
  checkJsonPayload,
  clampPeekBytes,
  clampPeekCount,
  publishResultText,
  rmqPublishAllowed,
} from "./rabbitmq-browser"

describe("RabbitMQ peek limits", () => {
  it("clamps the count to 1..50 and falls back on NaN", () => {
    expect(clampPeekCount(0)).toBe(1)
    expect(clampPeekCount(999)).toBe(RMQ_MAX_PEEK_COUNT)
    expect(clampPeekCount(7.9)).toBe(7)
    expect(clampPeekCount(Number.NaN)).toBe(10)
  })

  it("clamps the payload cap to 1..65536 bytes", () => {
    expect(clampPeekBytes(-5)).toBe(1)
    expect(clampPeekBytes(10_000_000)).toBe(RMQ_MAX_PEEK_BYTES)
  })
})

describe("publish JSON check", () => {
  it("accepts any JSON value and refuses an empty or broken body", () => {
    expect(checkJsonPayload("{\"id\": 1}").valid).toBe(true)
    expect(checkJsonPayload("[1, 2]").valid).toBe(true)
    expect(checkJsonPayload("   ").valid).toBe(false)
    expect(checkJsonPayload("{not json").valid).toBe(false)
  })
})

describe("publish result wording", () => {
  it("says a dropped message is not routed", () => {
    const text = publishResultText({ vhost: "/", targetKind: "queue", target: "missing", routed: false })
    expect(text).toContain("Not routed")
  })

  it("names the target when routed", () => {
    const text = publishResultText({ vhost: "/", targetKind: "exchange", target: "orders", routed: true })
    expect(text).toBe("Routed to exchange \"orders\".")
  })
})

describe("publish permission", () => {
  it("needs the grant and no read-only flag", () => {
    expect(rmqPublishAllowed({ allowRabbitMqPublish: true, readOnly: false })).toBe(true)
    expect(rmqPublishAllowed({ allowRabbitMqPublish: false })).toBe(false)
    expect(rmqPublishAllowed({ allowRabbitMqPublish: true, readOnly: true })).toBe(false)
    expect(rmqPublishAllowed(undefined)).toBe(false)
  })
})

