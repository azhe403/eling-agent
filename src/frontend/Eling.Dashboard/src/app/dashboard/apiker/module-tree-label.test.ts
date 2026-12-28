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
    expect(moduleTreeLabel(node("ACM", "Acme Logistics"))).toBe("ACM (Acme Logistics)")
  })

  it("is just the name without a description", () => {
    expect(moduleTreeLabel(node("ACM"))).toBe("ACM")
    expect(moduleTreeLabel(node("ACM", "   "))).toBe("ACM")
  })
})
