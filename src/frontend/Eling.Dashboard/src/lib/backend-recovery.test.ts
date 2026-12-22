import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

const answer = (status: number, body: unknown) => new Response(typeof body === "string" ? body : JSON.stringify(body), { status })
const envelope = (data: unknown) => ({ code: "ok", message: "x", data })

describe("backend recovery", () => {
  let up: boolean
  let probes: number

  beforeEach(() => {
    vi.useFakeTimers()
    vi.resetModules()
    up = false
    probes = 0
    vi.stubGlobal("fetch", vi.fn(async (url: string) => {
      if (url === "/api/health") probes++
      // What the Next dev proxy answers while the backend is away.
      return up ? answer(200, envelope("fine")) : answer(500, "Internal Server Error")
    }))
  })
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  const load = async () => ({ ...(await import("./api")), ...(await import("./backend-recovery")) })

  it("tells subscribers once when the backend answers again", async () => {
    const { apiFetch, subscribeBackendRecovery, backendEpoch } = await load()
    const recovered = vi.fn()
    subscribeBackendRecovery(recovered)

    const failed = apiFetch("/api/things").catch((e: unknown) => e)
    await vi.advanceTimersByTimeAsync(20_000)
    expect(await failed).toBeInstanceOf(Error)
    expect(probes).toBeGreaterThan(3)
    expect(recovered).not.toHaveBeenCalled()

    up = true
    await vi.advanceTimersByTimeAsync(20_000)
    expect(recovered).toHaveBeenCalledTimes(1)
    expect(backendEpoch()).toBe(1)
  })

  it("does not probe for an error the backend itself answered", async () => {
    const { apiFetch } = await load()
    vi.mocked(fetch).mockImplementation(async (url) => {
      if (url === "/api/health") probes++
      return answer(500, { code: "internal_error", message: "boom", data: null })
    })
    const failed = apiFetch("/api/things").catch((e: unknown) => e)
    await vi.advanceTimersByTimeAsync(20_000)
    await failed
    expect(probes).toBe(0)
  })

  it("waits longer each time the backend relapses right after a recovery", async () => {
    const { reportBackendDown, subscribeBackendRecovery } = await load()
    up = true
    const recovered = vi.fn()
    subscribeBackendRecovery(recovered)

    reportBackendDown()
    await vi.advanceTimersByTimeAsync(2_000)
    expect(recovered).toHaveBeenCalledTimes(1)

    reportBackendDown()
    await vi.advanceTimersByTimeAsync(2_000)
    expect(recovered).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(2_000)
    expect(recovered).toHaveBeenCalledTimes(2)
  })
})
