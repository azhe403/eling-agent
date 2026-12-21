import { act, renderHook } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { usePresetAutosave } from "./use-preset-autosave"

describe("usePresetAutosave", () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it("saves the newest inputs after the quiet period", async () => {
    const save = vi.fn().mockResolvedValue(undefined)
    const { result, rerender } = renderHook(
      ({ inputs }) => usePresetAutosave({ presetId: "p1", inputs, save }),
      { initialProps: { inputs: { body: "a" } } },
    )

    rerender({ inputs: { body: "ab" } })
    expect(save).not.toHaveBeenCalled()

    await act(async () => { vi.advanceTimersByTime(600) })

    expect(save).toHaveBeenCalledTimes(1)
    expect(save).toHaveBeenCalledWith("p1", { body: "ab" })
    expect(result.current.state).toBe("saved")
  })

  it("shows the error and retries on demand", async () => {
    const save = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(undefined)
    const { result } = renderHook(() =>
      usePresetAutosave({ presetId: "p1", inputs: { body: "x" }, save }))

    await act(async () => { vi.advanceTimersByTime(600) })
    expect(result.current.state).toBe("error")

    await act(async () => { result.current.retry() })

    expect(save).toHaveBeenCalledTimes(2)
    expect(result.current.state).toBe("saved")
  })

  it("writes the newest payload queued during an in-flight save", async () => {
    let finish!: () => void
    const save = vi.fn()
      .mockImplementationOnce(() => new Promise<void>((resolve) => { finish = resolve }))
      .mockResolvedValue(undefined)
    const { rerender } = renderHook(
      ({ inputs }) => usePresetAutosave({ presetId: "p1", inputs, save }),
      { initialProps: { inputs: { body: "a" } } },
    )

    await act(async () => { vi.advanceTimersByTime(600) })
    expect(save).toHaveBeenCalledTimes(1)
    expect(save).toHaveBeenLastCalledWith("p1", { body: "a" })

    rerender({ inputs: { body: "ab" } })
    await act(async () => { vi.advanceTimersByTime(600) })
    expect(save).toHaveBeenCalledTimes(1)

    await act(async () => { finish() })

    expect(save).toHaveBeenCalledTimes(2)
    expect(save).toHaveBeenLastCalledWith("p1", { body: "ab" })
  })

  it("waits for hydration before the first write", async () => {
    const save = vi.fn().mockResolvedValue(undefined)
    const { rerender } = renderHook(
      ({ hydrated }) => usePresetAutosave({ presetId: "p1", inputs: { body: "x" }, save, hydrated }),
      { initialProps: { hydrated: false } },
    )

    await act(async () => { vi.advanceTimersByTime(600) })
    expect(save).not.toHaveBeenCalled()

    rerender({ hydrated: true })
    await act(async () => { vi.advanceTimersByTime(600) })

    expect(save).toHaveBeenCalledTimes(1)
    expect(save).toHaveBeenCalledWith("p1", { body: "x" })
  })

  it("does nothing without a preset", async () => {
    const save = vi.fn()
    const { result } = renderHook(() => usePresetAutosave({ presetId: null, inputs: {}, save }))

    await act(async () => { vi.advanceTimersByTime(5_000) })

    expect(save).not.toHaveBeenCalled()
    expect(result.current.state).toBe("idle")
  })

  it("writes nothing while the tab matches the server copy", async () => {
    const save = vi.fn().mockResolvedValue(undefined)
    const { rerender } = renderHook(
      ({ dirty }) => usePresetAutosave({ presetId: "p1", inputs: { body: "a" }, save, dirty }),
      { initialProps: { dirty: false } },
    )

    await act(async () => { vi.advanceTimersByTime(600) })
    expect(save).not.toHaveBeenCalled()

    rerender({ dirty: true })
    await act(async () => { vi.advanceTimersByTime(600) })
    expect(save).toHaveBeenCalledTimes(1)
  })

  it("shows a conflict instead of a retryable error", async () => {
    const save = vi.fn().mockRejectedValue(new Error("409"))
    const { result } = renderHook(() => usePresetAutosave({
      presetId: "p1",
      inputs: { body: "x" },
      save,
      isConflict: (error) => (error as Error).message === "409",
    }))

    await act(async () => { vi.advanceTimersByTime(600) })

    expect(result.current.state).toBe("conflict")
  })
})
