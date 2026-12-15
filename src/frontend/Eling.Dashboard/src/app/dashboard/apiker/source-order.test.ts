import { describe, expect, it } from "vitest"

import { movedIds } from "./source-order"

describe("movedIds", () => {
  it("moves an entry one step in either direction", () => {
    expect(movedIds(["a", "b", "c"], "b", -1)).toEqual(["b", "a", "c"])
    expect(movedIds(["a", "b", "c"], "b", 1)).toEqual(["a", "c", "b"])
  })

  it("returns the same array at the edges or for an unknown id", () => {
    const ids = ["a", "b"]
    expect(movedIds(ids, "a", -1)).toBe(ids)
    expect(movedIds(ids, "b", 1)).toBe(ids)
    expect(movedIds(ids, "x", 1)).toBe(ids)
  })
})
