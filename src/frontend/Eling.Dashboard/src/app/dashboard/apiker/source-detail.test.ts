import { describe, expect, it } from "vitest"

import { isHttpUrl } from "./source-detail"

describe("isHttpUrl", () => {
  it("accepts only absolute http or https URLs", () => {
    expect(isHttpUrl("https://specs.example.com/openapi.json")).toBe(true)
    expect(isHttpUrl(" http://localhost:8080/swagger.json ")).toBe(true)
    expect(isHttpUrl("ftp://specs.example.com/x")).toBe(false)
    expect(isHttpUrl("/relative/openapi.json")).toBe(false)
    expect(isHttpUrl("not a url")).toBe(false)
    expect(isHttpUrl("")).toBe(false)
  })
})
