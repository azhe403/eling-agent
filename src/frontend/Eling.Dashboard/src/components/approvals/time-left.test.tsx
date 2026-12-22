import { act, cleanup, render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { formatTimeLeft, TimeLeft } from "./time-left"

describe("TimeLeft", () => {
  beforeEach(() => {
    vi.useFakeTimers()
    vi.setSystemTime("2026-12-22T10:00:00Z")
  })
  afterEach(() => {
    cleanup()
    vi.useRealTimers()
  })

  it("formats hours, minutes and seconds", () => {
    expect(formatTimeLeft(((3 * 60 + 22) * 60 + 14) * 1000)).toBe("3 h 22 min 14 s")
    expect(formatTimeLeft(61_000)).toBe("1 min 1 s")
    expect(formatTimeLeft(9_000)).toBe("9 s")
  })

  it("counts down every second and reports the expiry once", () => {
    const onExpired = vi.fn()
    render(<TimeLeft expiresAt="2026-12-22T10:01:01Z" onExpired={onExpired} />)
    expect(screen.getByText("1 min 1 s left")).toBeTruthy()

    act(() => vi.advanceTimersByTime(2000))
    expect(screen.getByText("59 s left")).toBeTruthy()
    expect(onExpired).not.toHaveBeenCalled()

    act(() => vi.advanceTimersByTime(65_000))
    expect(screen.getByText("expired")).toBeTruthy()
    expect(onExpired).toHaveBeenCalledTimes(1)
  })
})
