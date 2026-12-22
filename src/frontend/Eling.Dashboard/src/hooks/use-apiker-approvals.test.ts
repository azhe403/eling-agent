import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { useApikerPendingCount } from "./use-apiker-approvals"
import { apiFetch } from "@/lib/api"

vi.mock("@/lib/api", () => ({ apiFetch: vi.fn() }))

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
  approvals: (() => void) | null = null

  addEventListener(type: string, listener: () => void) {
    if (type === "approvals") this.approvals = listener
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

async function settle() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0)
  })
}

describe("useApikerPendingCount", () => {
  beforeEach(() => {
    FakeEventSource.instances = []
    vi.stubGlobal("EventSource", FakeEventSource)
    vi.useFakeTimers()
    vi.mocked(apiFetch).mockReset()
    vi.mocked(apiFetch).mockResolvedValue([{ id: "apr-1" }, { id: "apr-2" }])
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it("reads once on mount and counts the pending requests", async () => {
    const { result, unmount } = renderHook(() => useApikerPendingCount())
    await settle()

    expect(apiFetch).toHaveBeenCalledTimes(1)
    expect(apiFetch).toHaveBeenCalledWith("/api/apiker/approvals")
    expect(result.current).toBe(2)
    unmount()
  })

  it("re-reads when the dashboard stream signals approvals", async () => {
    const { unmount } = renderHook(() => useApikerPendingCount())
    await settle()
    expect(apiFetch).toHaveBeenCalledTimes(1)

    act(() => { FakeEventSource.instances[0].approvals?.() })
    await settle()

    expect(apiFetch).toHaveBeenCalledTimes(2)
    unmount()
  })

  it("does not poll while the stream is open", async () => {
    const { unmount } = renderHook(() => useApikerPendingCount())
    await settle()
    FakeEventSource.instances[0].readyState = FakeEventSource.OPEN

    act(() => { vi.advanceTimersByTime(10_000) })
    await settle()

    expect(FakeEventSource.instances).toHaveLength(1)
    expect(apiFetch).toHaveBeenCalledTimes(1)
    unmount()
  })
})
