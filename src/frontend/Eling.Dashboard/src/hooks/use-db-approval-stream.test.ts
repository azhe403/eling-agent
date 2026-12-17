import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { useDbApprovalStream } from "./use-db-approval-stream"

class FakeEventSource {
  static instances: FakeEventSource[] = []
  static CONNECTING = 0
  static OPEN = 1
  static CLOSED = 2

  url: string
  readyState = 0
  onopen: (() => void) | null = null
  onmessage: (() => void) | null = null
  onerror: (() => void) | null = null
  closed = false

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
    expect(FakeEventSource.instances[0].url).toBe("/api/db-approvals/stream")

    act(() => { FakeEventSource.instances[0].onmessage?.() })

    expect(first).toHaveBeenCalledTimes(1)
    expect(second).toHaveBeenCalledTimes(1)

    a.unmount()
    b.unmount()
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
