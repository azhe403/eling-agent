import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { subscribeDashboardEvents } from "./dashboard-events"
import { useDbApprovalStream } from "./use-db-approval-stream"

class FakeEventSource {
  static instances: FakeEventSource[] = []
  static CONNECTING = 0
  static OPEN = 1
  static CLOSED = 2

  url: string
  readyState = 0
  onopen: (() => void) | null = null
  onmessage: ((event: { data: string }) => void) | null = null
  onerror: (() => void) | null = null
  closed = false
  topics = new Map<string, (event: { data: string }) => void>()

  addEventListener(type: string, listener: (event: { data: string }) => void) {
    this.topics.set(type, listener)
  }

  emit(topic: string, data = "changed") {
    this.topics.get(topic)?.({ data })
  }

  constructor(url: string) {
    this.url = url
    FakeEventSource.instances.push(this)
  }

  close() {
    this.closed = true
    this.readyState = FakeEventSource.CLOSED
  }
}

describe("useDbApprovalStream", () => {
  beforeEach(() => {
    FakeEventSource.instances = []
    vi.stubGlobal("EventSource", FakeEventSource)
    vi.useFakeTimers()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it("shares one stream between listeners and notifies all on a frame", () => {
    const first = vi.fn()
    const second = vi.fn()
    const a = renderHook(() => useDbApprovalStream(first))
    const b = renderHook(() => useDbApprovalStream(second))

    expect(FakeEventSource.instances).toHaveLength(1)
    expect(FakeEventSource.instances[0].url).toBe("/api/events/stream")

    act(() => { FakeEventSource.instances[0].emit("approvals") })

    expect(first).toHaveBeenCalledTimes(1)
    expect(second).toHaveBeenCalledTimes(1)

    a.unmount()
    b.unmount()
    expect(FakeEventSource.instances[0].closed).toBe(true)
  })

  it("delivers each topic only to its own listeners, on one connection", () => {
    const onChange = vi.fn()
    const onNotifications = vi.fn()
    const onApiker = vi.fn()
    const hook = renderHook(() => useDbApprovalStream(onChange))
    const leave = subscribeDashboardEvents({ onNotifications, onApiker })

    expect(FakeEventSource.instances).toHaveLength(1)
    FakeEventSource.instances[0].emit("notifications", "{}")
    expect(onNotifications).toHaveBeenCalledWith("{}")
    expect(onApiker).not.toHaveBeenCalled()

    FakeEventSource.instances[0].emit("apiker")
    expect(onApiker).toHaveBeenCalledTimes(1)
    expect(onNotifications).toHaveBeenCalledTimes(1)
    expect(onChange).not.toHaveBeenCalled()

    hook.unmount()
    expect(FakeEventSource.instances[0].closed).toBe(false)
    leave()
    expect(FakeEventSource.instances[0].closed).toBe(true)
  })

  it("falls back to slow polling while the stream is down, then reconnects", () => {
    const onChange = vi.fn()
    renderHook(() => useDbApprovalStream(onChange))

    act(() => {
      FakeEventSource.instances[0].readyState = FakeEventSource.CLOSED
      FakeEventSource.instances[0].onerror?.()
    })
    act(() => { vi.advanceTimersByTime(5_000) })
    expect(FakeEventSource.instances).toHaveLength(2)

    const before = onChange.mock.calls.length
    act(() => { vi.advanceTimersByTime(30_000) })
    expect(onChange.mock.calls.length).toBeGreaterThan(before)
  })
})
