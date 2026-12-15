import { describe, expect, it } from "vitest"

import { conditionLabel, draftIsDirty, type HeaderDraft, draftToHeaders, formatHeaders, headerValueHasLineBreak, headersToDraft, inheritedHeaders, parseHeaders } from "./header-text"

describe("parseHeaders", () => {
  it("reads one header per line and keeps colons inside the value", () => {
    expect(parseHeaders("X-A: 1\n  Authorization:  Bearer a:b  \n\n")).toEqual([
      { name: "X-A", value: "1" },
      { name: "Authorization", value: "Bearer a:b" },
    ])
  })

  it("names the first bad line instead of dropping it", () => {
    expect(parseHeaders("X-A: 1\nnot a header")).toBe('Header line needs the form "Name: value": not a header')
    expect(parseHeaders(": nameless")).toContain("needs the form")
  })

  it("accepts an empty text as no headers", () => {
    expect(parseHeaders("")).toEqual([])
  })

  it("preserves enabled from a previous header with the same name", () => {
    const previous = [{ name: "X-A", value: "1", enabled: false }, { name: "X-B", value: "2" }]
    expect(parseHeaders("X-A: 1\nX-B: 2", previous)).toEqual([
      { name: "X-A", value: "1", enabled: false },
      { name: "X-B", value: "2", enabled: true },
    ])
    expect(parseHeaders("x-a: 1", previous)).toEqual([{ name: "x-a", value: "1", enabled: false }])
  })
})

describe("formatHeaders", () => {
  it("round-trips with parseHeaders", () => {
    const headers = [{ name: "X-A", value: "1" }, { name: "X-B", value: "a: b" }]
    expect(parseHeaders(formatHeaders(headers))).toEqual(headers)
    expect(formatHeaders(null)).toBe("")
  })
})

describe("inheritedHeaders", () => {
  const modules = {
    root: { id: "root", name: "Root", parentId: null, headers: [{ name: "X-Shared", value: "r" }, { name: "X-Root", value: "r" }] },
    mid: { id: "mid", name: "Mid", parentId: "root", headers: [{ name: "x-shared", value: "m" }] },
    leaf: { id: "leaf", name: "Leaf", parentId: "mid", headers: [{ name: "X-Leaf", value: "l" }] },
  }

  it("lists ancestors outermost first, without the module itself", () => {
    expect(inheritedHeaders("leaf", modules, []).map((group) => group.ownerName)).toEqual(["Root", "Mid"])
  })

  it("marks a header replaced by a nearer module or by the module's own", () => {
    const groups = inheritedHeaders("leaf", modules, [{ name: "X-Root", value: "own" }])
    expect(groups[0].headers).toEqual([
      { name: "X-Shared", value: "r", replaced: true },
      { name: "X-Root", value: "r", replaced: true },
    ])
    expect(groups[1].headers).toEqual([{ name: "x-shared", value: "m", replaced: false }])
  })

  it("skips modules without headers and survives a cycle", () => {
    const loop = { a: { id: "a", name: "A", parentId: "b", headers: [] }, b: { id: "b", name: "B", parentId: "a", headers: [{ name: "X", value: "1" }] } }
    expect(inheritedHeaders("a", loop, [])).toHaveLength(1)
  })
})


describe("header draft", () => {
  it("reads stored headers into editable rows", () => {
    expect(headersToDraft([{ name: "X-A", value: "a:b" }])).toEqual([
      { name: "X-A", value: "a:b", enabled: true },
    ])
  })

  it("omits a completely empty row", () => {
    expect(draftToHeaders([{ name: "", value: "", enabled: true }])).toEqual([])
  })

  it("rejects a row that has a value but no name", () => {
    expect(draftToHeaders([{ name: "", value: "orphan", enabled: true }])).toContain("name")
  })

  it("keeps colons inside a value", () => {
    expect(draftToHeaders([{ name: "Authorization", value: "Bearer a:b", enabled: true }])).toEqual([
      { name: "Authorization", value: "Bearer a:b", enabled: true },
    ])
  })

  it("reports dirty only when the stored headers change", () => {
    expect(draftIsDirty([{ name: "X-A", value: "1" }], [{ name: "X-A", value: "1", enabled: true }])).toBe(false)
    expect(draftIsDirty([{ name: "X-A", value: "1" }], [{ name: "X-A", value: "2", enabled: true }])).toBe(true)
  })
})

describe("headerValueHasLineBreak", () => {
  it("rejects a header value with a line break", () => {
    expect(headerValueHasLineBreak("a:b")).toBe(false)
    expect(headerValueHasLineBreak("a\nb")).toBe(true)
    expect(headerValueHasLineBreak("a\rb")).toBe(true)
  })
})

describe("header enable/disable", () => {
  it("reads stored headers as enabled unless enabled is false", () => {
    expect(headersToDraft([{ name: "X-A", value: "a:b" }])).toEqual([{ name: "X-A", value: "a:b", enabled: true }])
    expect(headersToDraft([{ name: "X-A", value: "1", enabled: false }])).toEqual([
      { name: "X-A", value: "1", enabled: false },
    ])
  })

  it("emits an explicit enabled flag", () => {
    expect(draftToHeaders([{ name: "X-A", value: "1", enabled: false }])).toEqual([
      { name: "X-A", value: "1", enabled: false },
    ])
    expect(draftToHeaders([{ name: "X-A", value: "1", enabled: true }])).toEqual([
      { name: "X-A", value: "1", enabled: true },
    ])
  })

  it("keeps empty-row rules regardless of enabled", () => {
    expect(draftToHeaders([{ name: "", value: "", enabled: false }])).toEqual([])
    expect(draftToHeaders([{ name: "", value: "orphan", enabled: false }])).toContain("name")
  })

  it("marks dirty when only enabled changes", () => {
    expect(draftIsDirty(
      [{ name: "X-A", value: "1", enabled: true }],
      [{ name: "X-A", value: "1", enabled: false }],
    )).toBe(true)
    expect(draftIsDirty(
      [{ name: "X-A", value: "1" }],
      [{ name: "X-A", value: "1", enabled: true }],
    )).toBe(false)
    expect(draftIsDirty(
      [{ name: "X-A", value: "1" }],
      [{ name: "x-a", value: "1", enabled: true }],
    )).toBe(true)
  })

  it("counts only enabled headers as replacing inherited ones", () => {
    const modules = {
      root: { id: "root", name: "Root", parentId: null, headers: [{ name: "X-A", value: "r" }] },
      mid: { id: "mid", name: "Mid", parentId: "root", headers: [{ name: "X-A", value: "m", enabled: false }] },
      leaf: { id: "leaf", name: "Leaf", parentId: "mid", headers: [] },
    }
    const groups = inheritedHeaders("leaf", modules, [{ name: "X-B", value: "1", enabled: false }])
    const root = groups.find((g) => g.ownerName === "Root")!
    expect(root.headers).toEqual([{ name: "X-A", value: "r", replaced: false }])
    const mid = groups.find((g) => g.ownerName === "Mid")!
    expect(mid.headers).toEqual([{ name: "X-A", value: "m", enabled: false, replaced: false }])
  })

  it("marks inherited replaced when a nearer header is enabled", () => {
    const modules = {
      root: { id: "root", name: "Root", parentId: null, headers: [{ name: "X-A", value: "r" }] },
      leaf: { id: "leaf", name: "Leaf", parentId: "root", headers: [] },
    }
    const groups = inheritedHeaders("leaf", modules, [{ name: "x-a", value: "own" }])
    expect(groups[0].headers[0].replaced).toBe(true)
  })
})

describe("header conditions", () => {
  it("round-trips a condition through the draft", () => {
    const stored = [{ name: "X-A", value: "1", onlyInEnvironments: [{ name: "Staging" }] }]
    const draft = headersToDraft(stored)
    expect(draft).toEqual([{ name: "X-A", value: "1", enabled: true, onlyIn: [{ name: "Staging", mode: "exact" }] }])
    expect(draftToHeaders(draft)).toEqual([
      { name: "X-A", value: "1", enabled: true, onlyInEnvironments: [{ name: "Staging", mode: "exact" }] },
    ])
  })

  it("keeps several entries and their contains mode", () => {
    const draft: HeaderDraft[] = [{
      name: "X-A", value: "1", enabled: true,
      onlyIn: [{ name: "Local", mode: "exact" }, { name: "Internal", mode: "contains" }],
    }]
    expect(draftToHeaders(draft)).toEqual([{
      name: "X-A", value: "1", enabled: true,
      onlyInEnvironments: [{ name: "Local", mode: "exact" }, { name: "Internal", mode: "contains" }],
    }])
  })

  it("keeps an exclusion and omits empty conditions", () => {
    expect(draftToHeaders([{ name: "X-A", value: "1", enabled: true, exceptIn: [{ name: "Dev", mode: "exact" }] }])).toEqual([
      { name: "X-A", value: "1", enabled: true, exceptInEnvironments: [{ name: "Dev", mode: "exact" }] },
    ])
    expect(draftToHeaders([{ name: "X-A", value: "1", enabled: true, onlyIn: [{ name: "  ", mode: "exact" }] }])).toEqual([
      { name: "X-A", value: "1", enabled: true },
    ])
  })

  it("marks dirty when only the condition changes", () => {
    expect(draftIsDirty(
      [{ name: "X-A", value: "1" }],
      [{ name: "X-A", value: "1", enabled: true, onlyIn: [{ name: "Staging", mode: "exact" }] }],
    )).toBe(true)
    // Switching one entry to contains is a change too.
    expect(draftIsDirty(
      [{ name: "X-A", value: "1", onlyInEnvironments: [{ name: "Staging", mode: "exact" }] }],
      [{ name: "X-A", value: "1", enabled: true, onlyIn: [{ name: "Staging", mode: "contains" }] }],
    )).toBe(true)
    expect(draftIsDirty(
      [{ name: "X-A", value: "1", onlyInEnvironments: [{ name: "Staging", mode: "exact" }] }],
      [{ name: "X-A", value: "1", enabled: true, onlyIn: [{ name: "Staging", mode: "exact" }] }],
    )).toBe(false)
  })

  it("labels a conditional header, and nothing for an unconditional one", () => {
    expect(conditionLabel({})).toBeNull()
    expect(conditionLabel({ onlyInEnvironments: [{ name: "Staging" }] })).toBe("only: Staging")
    expect(conditionLabel({
      onlyInEnvironments: [{ name: "Staging" }, { name: "Internal", contains: true }],
      exceptInEnvironments: [{ name: "Dev" }, { name: "Prod" }],
    })).toBe("only: Staging, Internal (contains) · except: Dev, Prod")
  })

  it("keeps conditions when the text editor rewrites the same name", () => {
    const previous = [{ name: "X-A", value: "1", exceptInEnvironments: [{ name: "Dev" }] }]
    expect(parseHeaders("x-a: 2", previous)).toEqual([
      { name: "x-a", value: "2", enabled: true, exceptInEnvironments: [{ name: "Dev" }] },
    ])
  })
})
