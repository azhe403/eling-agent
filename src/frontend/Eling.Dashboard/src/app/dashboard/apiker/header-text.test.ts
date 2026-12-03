import { describe, expect, it } from "vitest"

import { formatHeaders, inheritedHeaders, parseHeaders } from "./header-text"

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
