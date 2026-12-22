import { describe, expect, it } from "vitest"

import {
  TREE_DEFAULT_WIDTH,
  TREE_MAX_WIDTH,
  TREE_MIN_WIDTH,
  TREE_WIDE_DEFAULT_WIDTH,
  clampTreeWidth,
  parseTreeWidth,
  resolveTreeWidth,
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

  it("remembers nothing for anything else, the old stored default included", () => {
    expect(parseTreeWidth(undefined)).toBeNull()
    expect(parseTreeWidth("420")).toBeNull()
    expect(parseTreeWidth(null)).toBeNull()
    expect(parseTreeWidth(TREE_DEFAULT_WIDTH)).toBeNull()
  })
})

describe("resolveTreeWidth", () => {
  it("follows the screen until the panel is dragged", () => {
    expect(resolveTreeWidth(null, false)).toBe(TREE_DEFAULT_WIDTH)
    expect(resolveTreeWidth(null, true)).toBe(TREE_WIDE_DEFAULT_WIDTH)
    expect(resolveTreeWidth(320, true)).toBe(320)
  })
})
