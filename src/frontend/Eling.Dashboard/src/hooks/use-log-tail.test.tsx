import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"
import { act, renderHook } from "@testing-library/react"

import { useLogTail } from "./use-log-tail"

class FakeEventSource {
  static instances: FakeEventSource[] = []
  onopen: (() => void) | null = null
  onmessage: ((event: { data: string }) => void) | null = null
  onerror: (() => void) | null = null
  readyState = 1

  constructor(readonly url: string) {
    FakeEventSource.instances.push(this)
  }

  close(): void {}
}

const PRODUCTION_TEXT = "2026-12-25 [INF] one [env:Production]"
const PRODUCTION_JSON = '{"Level":"Information","Properties":{"AspNetEnvironment":"Production"}}'
const DEVELOPMENT_JSON = '{"Level":"Information","Properties":{"AspNetEnvironment":"Development"}}'

function send(...lines: string[]) {
  act(() => {
    for (const line of lines) {
      FakeEventSource.instances.at(-1)!.onmessage?.({ data: JSON.stringify({ line }) })
    }
  })
}

describe("useLogTail environment filter", () => {
  beforeEach(() => {
    FakeEventSource.instances = []
    vi.stubGlobal("EventSource", FakeEventSource)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("asks for one environment and keeps only its lines", () => {
    const { result } = renderHook(() =>
      useLogTail({ level: "all", contains: "", environment: "Production", enabled: true })
    )

    expect(FakeEventSource.instances.at(-1)!.url).toContain("environment=Production")
    send(PRODUCTION_TEXT, DEVELOPMENT_JSON, PRODUCTION_JSON)
    expect(result.current.lines).toEqual([PRODUCTION_TEXT, PRODUCTION_JSON])
  })

  it("keeps every environment when none is chosen", () => {
    const { result } = renderHook(() => useLogTail({ level: "all", contains: "", enabled: true }))

    expect(FakeEventSource.instances.at(-1)!.url).not.toContain("environment")
    send(PRODUCTION_JSON, DEVELOPMENT_JSON)
    expect(result.current.lines).toHaveLength(2)
  })
})
