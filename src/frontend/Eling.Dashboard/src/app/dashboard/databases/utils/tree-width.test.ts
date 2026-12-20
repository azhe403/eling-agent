import { describe, expect, it } from "vitest"

import {
  TREE_DEFAULT_WIDTH,
  TREE_MAX_WIDTH,
  TREE_MIN_WIDTH,
  clampTreeWidth,
  parseTreeWidth,
} from "./tree-width"

describe("clampTreeWidth", () => {
  it("keeps a width inside the bounds", () => {
    expect(clampTreeWidth(320)).toBe(320)
  })

  it("clamps to the minimum and maximum", () => {
    expect(clampTreeWidth(10)).toBe(TREE_MIN_WIDTH)
    expect(clampTreeWidth(10_000)).toBe(TREE_MAX_WIDTH)
  })

  it("rounds and rejects nonsense", () => {
    expect(clampTreeWidth(320.4)).toBe(320)
    expect(clampTreeWidth(Number.NaN)).toBe(TREE_DEFAULT_WIDTH)
  })
})

describe("parseTreeWidth", () => {
  it("reads a stored number through the clamp", () => {
    expect(parseTreeWidth(420)).toBe(420)
    expect(parseTreeWidth(1)).toBe(TREE_MIN_WIDTH)
  })

  it("falls back to the default for anything else", () => {
    expect(parseTreeWidth(undefined)).toBe(TREE_DEFAULT_WIDTH)
    expect(parseTreeWidth("420")).toBe(TREE_DEFAULT_WIDTH)
    expect(parseTreeWidth(null)).toBe(TREE_DEFAULT_WIDTH)
  })
})
