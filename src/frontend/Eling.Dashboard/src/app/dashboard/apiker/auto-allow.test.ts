import { describe, expect, it } from "vitest"

import { windowMethodLabel } from "./auto-allow"

describe("auto-allow display", () => {
  it("names the method a window covers, and the legacy reach without one", () => {
    expect(windowMethodLabel({ method: "delete" })).toBe("DELETE")
    expect(windowMethodLabel({ method: "POST" })).toBe("POST")
    expect(windowMethodLabel({ method: null })).toBe("all but DELETE")
    expect(windowMethodLabel({})).toBe("all but DELETE")
  })
})
