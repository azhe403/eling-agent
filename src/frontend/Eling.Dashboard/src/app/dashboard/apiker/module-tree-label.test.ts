import { describe, expect, it } from "vitest"

import type { ApikerNode } from "./apiker-client"
import { moduleTreeLabel } from "./module-tree-label"

const node = (name: string, description?: string | null): ApikerNode => ({
  id: name,
  name,
  parentId: null,
  description,
  children: [],
})

describe("moduleTreeLabel", () => {
  it("appends the description in parentheses", () => {
    expect(moduleTreeLabel(node("IBL", "Iron Bird Logistics"))).toBe("IBL (Iron Bird Logistics)")
  })

  it("is just the name without a description", () => {
    expect(moduleTreeLabel(node("IBL"))).toBe("IBL")
    expect(moduleTreeLabel(node("IBL", "   "))).toBe("IBL")
  })
})
