import { describe, expect, it } from "vitest"

import {
  claudeSignInCommand,
  formatTokens,
  keyWouldBeDropped,
  modelNames,
  parseTokens,
  serverOf,
  sizeOf,
  type ProviderProfile,
} from "./providers-model"

const apiProfile: ProviderProfile = {
  id: "p1",
  name: "Gateway",
  kind: "api",
  enabled: true,
  baseUrl: "https://gateway.example.test/v1",
  model: "model-a",
  hasKey: true,
  programPath: null,
  modelsCached: ["model-b"],
  isDefault: true,
  contextSizes: { "model-b": 131072 },
  manualContextSizes: { "model-a": 200000 },
  estimatedContextSizes: { "model-b": 1000000 },
}

describe("serverOf", () => {
  it("compares scheme, host and port, not the path", () => {
    expect(serverOf("https://gateway.example.test/v1")).toBe("https://gateway.example.test")
    expect(serverOf("https://Gateway.example.test:443/other")).toBe("https://gateway.example.test")
    expect(serverOf("http://gateway.example.test")).not.toBe(serverOf("https://gateway.example.test"))
  })

  it("is null for an empty or non-web text", () => {
    expect(serverOf("")).toBeNull()
    expect(serverOf(null)).toBeNull()
    expect(serverOf("ftp://gateway.example.test")).toBeNull()
    expect(serverOf("not a url")).toBeNull()
  })
})

describe("keyWouldBeDropped", () => {
  it("is true only when a stored key would leave its server", () => {
    expect(keyWouldBeDropped(apiProfile, "https://gateway.example.test/v2")).toBe(false)
    expect(keyWouldBeDropped(apiProfile, "https://other.example.test/v1")).toBe(true)
    expect(keyWouldBeDropped({ ...apiProfile, hasKey: false }, "https://other.example.test/v1")).toBe(false)
  })
})

describe("parseTokens and formatTokens", () => {
  it("reads sizes with k and M units and keeps the backend range", () => {
    expect(parseTokens("200k")).toBe(200000)
    expect(parseTokens("1M")).toBe(1000000)
    expect(parseTokens("1.5m")).toBe(1500000)
    expect(parseTokens("131072")).toBe(131072)
    expect(parseTokens("999")).toBeNull()
    expect(parseTokens("101M")).toBeNull()
    expect(parseTokens("abc")).toBeNull()
  })

  it("writes sizes back in short form", () => {
    expect(formatTokens(200000)).toBe("200k")
    expect(formatTokens(1000000)).toBe("1M")
    expect(formatTokens(512)).toBe("512")
  })
})

describe("sizeOf and modelNames", () => {
  it("prefers a size entered by hand, then a known one, then an estimate", () => {
    expect(sizeOf(apiProfile, "model-a")).toEqual({ tokens: 200000, source: "entered" })
    expect(sizeOf(apiProfile, "model-b")).toEqual({ tokens: 131072, source: "known" })
    expect(sizeOf({ ...apiProfile, contextSizes: {} }, "model-b")).toEqual({ tokens: 1000000, source: "estimate" })
    expect(sizeOf(apiProfile, "model-c")).toBeNull()
  })

  it("lists the cached, chosen and sized models once, sorted", () => {
    expect(modelNames(apiProfile)).toEqual(["model-a", "model-b"])
  })
})

describe("claudeSignInCommand", () => {
  it("names the program when its path is known, and claude otherwise", () => {
    expect(claudeSignInCommand("/usr/bin/claude")).toBe('"/usr/bin/claude" auth login')
    expect(claudeSignInCommand(null)).toBe("claude auth login")
  })
})
