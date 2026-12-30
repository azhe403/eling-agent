import { describe, expect, it } from "vitest"

import { applyTreeChange, EMPTY_TREE_STATE } from "./tree-state"

describe("applyTreeChange", () => {
  it("collapses a module and reopens it", () => {
    const closed = applyTreeChange(EMPTY_TREE_STATE, { section: "collapsedModules", key: "m1", open: false })
    expect(closed.collapsedModules).toEqual(["m1"])

    const opened = applyTreeChange(closed, { section: "collapsedModules", key: "m1", open: true })
    expect(opened.collapsedModules).toEqual([])
  })

  it("keeps the other folders when one changes", () => {
    const one = applyTreeChange(EMPTY_TREE_STATE, { section: "openFolders", key: "a", open: true })
    const two = applyTreeChange(one, { section: "openFolders", key: "b", open: true })

    expect(two.openFolders).toEqual(["a", "b"])
    expect(applyTreeChange(two, { section: "openFolders", key: "a", open: false }).openFolders).toEqual(["b"])
  })

  it("inverts open for the scratchpad root and ignores its key", () => {
    const closed = applyTreeChange(EMPTY_TREE_STATE, { section: "scratchCollapsed", open: false })
    expect(closed.scratchCollapsed).toBe(true)

    const opened = applyTreeChange(closed, { section: "scratchCollapsed", key: "x", open: true })
    expect(opened.scratchCollapsed).toBe(false)
  })

  it("does not touch the other sections", () => {
    const next = applyTreeChange(EMPTY_TREE_STATE, { section: "openScratchFolders", key: "f", open: true })

    expect(next.openScratchFolders).toEqual(["f"])
    expect(next.openFolders).toEqual([])
    expect(next.collapsedModules).toEqual([])
  })
})
