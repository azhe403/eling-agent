import { describe, expect, it, vi } from "vitest"

import { parseHealthUrl, probeJobHealth } from "./health-probe"

describe("parseHealthUrl", () => {
  it("reads an explicit URL and normalizes a wildcard host", () => {
    expect(parseHealthUrl("dotnet run --urls http://*:14031")).toBe("http://127.0.0.1:14031")
    expect(parseHealthUrl("next dev -H 0.0.0.0 -p 4427")).toBe("http://127.0.0.1:4427")
    expect(parseHealthUrl("curl http://localhost:8080/x")).toBe("http://localhost:8080")
  })

  it("reads a loopback host:port and a bare port flag", () => {
    expect(parseHealthUrl("vite --host localhost:5173")).toBe("http://127.0.0.1:5173")
    expect(parseHealthUrl("node server.js --port=3000")).toBe("http://127.0.0.1:3000")
  })

  it("returns null for a command that serves nothing", () => {
    expect(parseHealthUrl("dotnet watch --non-interactive")).toBeNull()
  })
})

describe("probeJobHealth", () => {
  const answer = (status: number) => Promise.resolve(new Response(null, { status }))

  it("accepts the first standard path that answers 2xx", async () => {
    const fetchImpl = vi.fn((url: string) =>
      url.endsWith("/hc") ? answer(404) : url.endsWith("/health") ? answer(200) : Promise.reject(new Error("down")),
    ) as unknown as typeof fetch

    const result = await probeJobHealth("http://127.0.0.1:4427", fetchImpl)

    expect(result).toEqual({ kind: "ok", path: "/health", status: 200 })
    expect(fetchImpl).toHaveBeenCalledTimes(2)
  })

  it("reports the last non-2xx answer when no path is ok", async () => {
    const fetchImpl = vi.fn(() => answer(503)) as unknown as typeof fetch

    const result = await probeJobHealth("http://127.0.0.1:4427", fetchImpl)

    expect(result.kind).toBe("non-2xx")
    expect(result.status).toBe(503)
  })

  it("reports unreachable when every path fails to connect", async () => {
    const fetchImpl = vi.fn(() => Promise.reject(new Error("ECONNREFUSED"))) as unknown as typeof fetch

    const result = await probeJobHealth("http://127.0.0.1:4427", fetchImpl)

    expect(result.kind).toBe("unreachable")
  })
})
