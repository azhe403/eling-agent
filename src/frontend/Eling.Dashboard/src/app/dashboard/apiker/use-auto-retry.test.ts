import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { retryDelay, useAutoRetry } from "./use-auto-retry"

describe("retryDelay", () => {
  it("doubles from 2s and caps at 30s", () => {
    expect(retryDelay(0)).toBe(0)
    expect(retryDelay(1)).toBe(2_000)
    expect(retryDelay(2)).toBe(4_000)
    expect(retryDelay(3)).toBe(8_000)
    expect(retryDelay(5)).toBe(30_000)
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

  it("retries at once and does not fire twice", () => {
    const retry = vi.fn()
    const { result } = renderHook(() => useAutoRetry(2, retry))

    act(() => result.current.retryNow())
    expect(retry).toHaveBeenCalledOnce()
    act(() => { vi.advanceTimersByTime(60_000) })
    expect(retry).toHaveBeenCalledOnce()
  })
})
