import { describe, expect, it } from "vitest"

import { isTrackedByUrlSource } from "./source-tracking"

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
