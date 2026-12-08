import { describe, expect, it } from "vitest"

import { fallbackTabId, parseStoredTabs, pruneTabs, serializeTabs } from "./tabs-state"

describe("parseStoredTabs", () => {
  it("restores what was serialized, including a module tab's section", () => {
    const tabs = [
      { id: "req-1", name: "GET /a", moduleId: "mod-1" },
      { id: "module:mod-1", name: "Order", moduleId: "mod-1", section: "environments" as const },
      { id: "scratch-1", name: "curl", moduleId: null },
    ]
    expect(parseStoredTabs(serializeTabs(tabs))).toEqual(tabs)
  })

  it.each([null, "", "not json", "{}", "5"])("gives no tabs for %j", (raw) => {
    expect(parseStoredTabs(raw)).toEqual([])
  })

  it("skips broken entries, duplicates and unknown sections", () => {
    const raw = JSON.stringify([
      { id: "a", name: "A", moduleId: null, section: "nope", extra: 1 },
      { id: "a", name: "again", moduleId: null },
      { id: 3, name: "x", moduleId: null },
      { id: "b", name: "B" },
      null,
    ])
    expect(parseStoredTabs(raw)).toEqual([{ id: "a", name: "A", moduleId: null }])
  })

  it("stores nothing when no tab is open", () => {
    expect(serializeTabs([])).toBeNull()
  })
})

describe("parseStoredTabs with sub tabs", () => {
  it("round-trips a child tab under its parent", () => {
    const tabs = [
      { id: "req-1", name: "GET /orders", moduleId: "mod-1" },
      { id: "req-1::preset-1", name: "Big page", moduleId: "mod-1", parentId: "req-1" },
    ]
    expect(parseStoredTabs(serializeTabs(tabs))).toEqual(tabs)
  })

  it("drops a child whose parent is not stored", () => {
    const raw = JSON.stringify([{ id: "req-1::preset-1", name: "Big page", moduleId: "mod-1", parentId: "req-1" }])
    expect(parseStoredTabs(raw)).toEqual([])
  })

  it("drops a parentId that does not reference a stored tab", () => {
    const raw = JSON.stringify([{ id: "req-1", name: "GET /orders", moduleId: "mod-1", parentId: "req-404" }])
    expect(parseStoredTabs(raw)).toEqual([{ id: "req-1", name: "GET /orders", moduleId: "mod-1" }])
  })

  it("keeps two presets with the same name distinct by id", () => {
    const raw = JSON.stringify([
      { id: "req-1", name: "GET /orders", moduleId: "mod-1" },
      { id: "req-1::preset-1", name: "Same", moduleId: "mod-1", parentId: "req-1" },
      { id: "req-1::preset-2", name: "Same", moduleId: "mod-1", parentId: "req-1" },
    ])
    expect(parseStoredTabs(raw).map((t) => t.id)).toEqual(["req-1", "req-1::preset-1", "req-1::preset-2"])
  })
})

describe("pruneTabs", () => {
  const names = new Map([["req-1", "GET /orders renamed"]])
  const owners = new Map<string, string | null>([["req-1", "mod-1"]])

  it("renames children from the preset list", () => {
    const childNames = new Map([["req-1::preset-1", "New preset name"]])
    const tabs = [
      { id: "req-1", name: "old", moduleId: "mod-1" },
      { id: "req-1::preset-1", name: "old", moduleId: "mod-1", parentId: "req-1" },
    ]
    expect(pruneTabs(tabs, names, childNames, owners).map((t) => t.name)).toEqual([
      "GET /orders renamed",
      "New preset name",
    ])
  })

  it("closes a child whose preset is gone", () => {
    const tabs = [
      { id: "req-1", name: "x", moduleId: "mod-1" },
      { id: "req-1::preset-9", name: "gone", moduleId: "mod-1", parentId: "req-1" },
    ]
    expect(pruneTabs(tabs, names, new Map(), owners).map((t) => t.id)).toEqual(["req-1"])
  })

  it("closes a child whose parent request was removed by a reimport", () => {
    const tabs = [{ id: "req-1::preset-1", name: "p", moduleId: "mod-1", parentId: "req-1" }]
    expect(pruneTabs(tabs, new Map(), new Map([["req-1::preset-1", "p"]]), new Map())).toEqual([])
  })
})

describe("fallbackTabId", () => {
  const tabs = [
    { id: "req-1", name: "A", moduleId: "mod-1" },
    { id: "req-1::preset-1", name: "A1", moduleId: "mod-1", parentId: "req-1" },
    { id: "req-2", name: "B", moduleId: "mod-1" },
  ]

  it("lands on the parent when a closed sub tab was active", () => {
    expect(fallbackTabId(tabs, new Set(["req-1::preset-1"]), tabs[1])).toBe("req-1")
  })

  it("lands on the last remaining tab when the parent closed too", () => {
    expect(fallbackTabId(tabs, new Set(["req-1", "req-1::preset-1"]), tabs[0])).toBe("req-2")
  })

  it("gives an empty id when nothing remains", () => {
    expect(fallbackTabId(tabs, new Set(["req-1", "req-1::preset-1", "req-2"]), tabs[2])).toBe("")
  })
})
