import { describe, expect, it } from "vitest"

import { parseStoredTabs, serializeTabs } from "./tabs-state"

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
