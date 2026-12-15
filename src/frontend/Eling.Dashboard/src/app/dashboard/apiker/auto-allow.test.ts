import { describe, expect, it } from "vitest"

import { minutesLeft, windowMethodLabel } from "./auto-allow"

describe("auto-allow display", () => {
  it("names the method a window covers, and the legacy reach without one", () => {
    expect(windowMethodLabel({ method: "delete" })).toBe("DELETE")
    expect(windowMethodLabel({ method: "POST" })).toBe("POST")
    expect(windowMethodLabel({ method: null })).toBe("all but DELETE")
    expect(windowMethodLabel({})).toBe("all but DELETE")
  })

  it("counts whole minutes left, never below one", () => {
    const now = Date.parse("2026-12-15T10:00:00Z")
    expect(minutesLeft("2026-12-15T10:04:10Z", now)).toBe(5)
    expect(minutesLeft("2026-12-15T10:00:01Z", now)).toBe(1)
  })
})
