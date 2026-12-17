import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { ApiError } from "@/lib/api"

import { isTransientError, RETRY_MAX_ATTEMPTS, retryDelay, useAutoRetry } from "./use-auto-retry"

describe("retryDelay", () => {
  it("doubles from 2s and caps at 30s", () => {
    expect(retryDelay(0)).toBe(0)
    expect(retryDelay(1)).toBe(2_000)
    expect(retryDelay(2)).toBe(4_000)
    expect(retryDelay(3)).toBe(8_000)
    expect(retryDelay(5)).toBe(30_000)
  })
})

describe("isTransientError", () => {
  it("retries only what can heal by itself", () => {
    expect(isTransientError(new ApiError(500, "internal_error", "boom"))).toBe(true)
    expect(isTransientError(new ApiError(503, "service_unavailable", "down"))).toBe(true)
    expect(isTransientError(new ApiError(408, "request_timeout", "slow"))).toBe(true)
    expect(isTransientError(new ApiError(429, "too_many_requests", "later"))).toBe(true)
    expect(isTransientError(new TypeError("Failed to fetch"))).toBe(true)
    expect(isTransientError(new DOMException("timed out", "TimeoutError"))).toBe(true)
  })

  it("never retries a final answer", () => {
    expect(isTransientError(new ApiError(404, "not_found", "gone"))).toBe(false)
    expect(isTransientError(new ApiError(404, "http_error", "gone"))).toBe(false)
    expect(isTransientError(new ApiError(400, "bad_request", "no"))).toBe(false)
    expect(isTransientError(new DOMException("aborted", "AbortError"))).toBe(false)
    expect(isTransientError(new Error("other"))).toBe(false)
    expect(isTransientError(null)).toBe(false)
  })
})

describe("useAutoRetry", () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it("retries after the delay of the first failure", () => {
    const retry = vi.fn()
    const { result } = renderHook(() => useAutoRetry(1, retry))

    expect(result.current.retryInMs).toBe(2_000)
    act(() => { vi.advanceTimersByTime(1_999) })
    expect(retry).not.toHaveBeenCalled()
    act(() => { vi.advanceTimersByTime(1) })
    expect(retry).toHaveBeenCalledOnce()
  })

  it("waits longer after each further failure", () => {
    const retry = vi.fn()
    const { rerender } = renderHook(
      ({ failures }: { failures: number }) => useAutoRetry(failures, retry),
      { initialProps: { failures: 1 } })

    rerender({ failures: 3 })
    act(() => { vi.advanceTimersByTime(7_999) })
    expect(retry).not.toHaveBeenCalled()
    act(() => { vi.advanceTimersByTime(1) })
    expect(retry).toHaveBeenCalledOnce()
  })

  it("clears the wait when a load succeeds", () => {
    const retry = vi.fn()
    const { rerender } = renderHook(
      ({ failures }: { failures: number }) => useAutoRetry(failures, retry),
      { initialProps: { failures: 2 } })

    rerender({ failures: 0 })
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).not.toHaveBeenCalled()
  })

  it("does not retry a final error", () => {
    const retry = vi.fn()
    const final = new ApiError(404, "not_found", "gone")
    const { result } = renderHook(() => useAutoRetry(1, retry, { enabled: isTransientError(final) }))

    expect(result.current.retryInMs).toBeNull()
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).not.toHaveBeenCalled()
  })

  it("retries a server error only until the attempt limit", () => {
    const retry = vi.fn()
    const transient = new ApiError(500, "internal_error", "boom")
    const { result, rerender } = renderHook(
      ({ failures }: { failures: number }) =>
        useAutoRetry(failures, retry, { enabled: isTransientError(transient) }),
      { initialProps: { failures: 1 } })

    act(() => { vi.advanceTimersByTime(2_000) })
    expect(retry).toHaveBeenCalledOnce()

    rerender({ failures: RETRY_MAX_ATTEMPTS })
    expect(result.current.exhausted).toBe(true)
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).toHaveBeenCalledOnce()
  })

  it("retries at once and does not fire twice", () => {
    const retry = vi.fn()
    const { result } = renderHook(() => useAutoRetry(2, retry))

    act(() => result.current.retryNow())
    expect(retry).toHaveBeenCalledOnce()
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).toHaveBeenCalledOnce()
  })

  it("clears the pending retry on unmount", () => {
    const retry = vi.fn()
    const { unmount } = renderHook(() => useAutoRetry(1, retry))

    unmount()
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).not.toHaveBeenCalled()
  })
})
