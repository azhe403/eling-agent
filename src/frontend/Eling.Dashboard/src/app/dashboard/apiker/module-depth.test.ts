import { describe, expect, it } from "vitest"

import { canNestUnder, MAX_MODULE_DEPTH } from "./module-depth"

describe("canNestUnder", () => {
  it("matches the backend cap of ten 1-based levels", () => {
    expect(MAX_MODULE_DEPTH).toBe(10)
    // A row at 0-based depth 8 is backend depth 9: its child is the tenth level.
    expect(canNestUnder(8)).toBe(true)
    // 0-based 9 is backend depth 10: a child would be the eleventh.
    expect(canNestUnder(9)).toBe(false)
    expect(canNestUnder(0)).toBe(true)
  })
})
