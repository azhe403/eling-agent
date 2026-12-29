import { describe, expect, it } from "vitest"

import type { ApikerScratchEntry } from "./apiker-client"
import { buildScratchTree, cleanFolderPath } from "./scratch-tree"

const entry = (id: string, folder?: string): ApikerScratchEntry => ({ id, name: id, steps: [], folder })

describe("buildScratchTree", () => {
  it("keeps root entries at the top and counts every level", () => {
    const tree = buildScratchTree([entry("a"), entry("b", "x"), entry("c", "x/y")], ["x", "x/y"])
    expect(tree.entries.map((e) => e.id)).toEqual(["a"])
    expect(tree.total).toBe(3)
    expect(tree.folders[0].total).toBe(2)
    expect(tree.folders[0].folders[0].entries.map((e) => e.id)).toEqual(["c"])
  })

  it("shows an empty folder and builds one an entry points at", () => {
    const tree = buildScratchTree([entry("a", "ghost")], ["empty"])
    expect(tree.folders.map((f) => f.name)).toEqual(["empty", "ghost"])
    expect(tree.folders[0].total).toBe(0)
  })

  it("keeps the server's folder order, first seen", () => {
    expect(buildScratchTree([], ["b", "A", "c"]).folders.map((f) => f.name)).toEqual(["b", "A", "c"])
  })
})

describe("cleanFolderPath", () => {
  it("trims, drops blank parts and rejects an empty path", () => {
    expect(cleanFolderPath(" a / b// c ")).toBe("a/b/c")
    expect(cleanFolderPath(" / ")).toBeNull()
  })
})
