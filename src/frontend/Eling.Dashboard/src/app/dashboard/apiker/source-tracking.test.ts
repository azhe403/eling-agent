import { describe, expect, it } from "vitest"

import { emptyInputs } from "./request-inputs"
import { hasLocalEdits, isTrackedByUrlSource } from "./source-tracking"

describe("isTrackedByUrlSource", () => {
  it("is true only for a spec request whose source is a URL", () => {
    expect(isTrackedByUrlSource({ source: "openapi" }, { kind: "url" })).toBe(true)
  })

  it("is false for a file source, a manual request or missing data", () => {
    expect(isTrackedByUrlSource({ source: "openapi" }, { kind: "file" })).toBe(false)
    expect(isTrackedByUrlSource({ source: "manual" }, { kind: "url" })).toBe(false)
    expect(isTrackedByUrlSource({ source: "curl" }, { kind: "url" })).toBe(false)
    expect(isTrackedByUrlSource(undefined, { kind: "url" })).toBe(false)
    expect(isTrackedByUrlSource({ source: "openapi" }, undefined)).toBe(false)
  })
})

describe("hasLocalEdits", () => {
  it("is false while the tab was never touched", () => {
    expect(hasLocalEdits(undefined, emptyInputs("{}"))).toBe(false)
  })

  it("is false when the tab matches the stored values again", () => {
    const stored = emptyInputs("{}")
    const edited = { ...stored, body: "changed" }
    expect(hasLocalEdits(edited, stored)).toBe(true)
    expect(hasLocalEdits({ ...stored }, stored)).toBe(false)
  })

  it("ignores the order the parameters were added in", () => {
    const stored = emptyInputs(null)
    const one = { ...stored, query: { b: "1", a: "2" } }
    const other = { ...stored, query: { a: "2", b: "1" } }
    expect(hasLocalEdits(one, other)).toBe(false)
  })

  it("is true for a changed field, value or form row", () => {
    const stored = emptyInputs("{}")
    expect(hasLocalEdits({ ...stored, path: { id: "1" } }, stored)).toBe(true)
    expect(hasLocalEdits({ ...stored, query: { q: "x" } }, stored)).toBe(true)
    expect(hasLocalEdits({ ...stored, bodyType: "json" }, stored)).toBe(true)
    expect(hasLocalEdits(
      { ...stored, formFields: [{ name: "a", value: "1", enabled: true, isFile: false }] },
      stored),).toBe(true)
  })
})
