import { afterEach, describe, expect, it, vi } from "vitest"

import {
  chosenForModule,
  parseEnvironmentChoices,
  rememberChoice,
} from "./environment-choices"

describe("per-module environment choice", () => {
  it("keeps each module's pick when another module is picked later", () => {
    // Pick in A, pick in B, return to A: A must still show its own choice.
    let choices = rememberChoice({}, "module-a", "staging")
    choices = rememberChoice(choices, "module-b", "prod")

    expect(chosenForModule(choices, "prod", "module-a")).toBe("staging")
    expect(chosenForModule(choices, "prod", "module-b")).toBe("prod")
  })

  it("remembers an explicit Default pick for that module only", () => {
    const choices = rememberChoice({ "module-a": "staging" }, "module-a", "")

    expect(chosenForModule(choices, "prod", "module-a")).toBe("")
    expect(chosenForModule(choices, "prod", "module-b")).toBe("prod")
  })

  it("follows the last name chosen anywhere for a module without its own entry", () => {
    expect(chosenForModule({}, "prod", "module-c")).toBe("prod")
    expect(chosenForModule({}, "", "module-c")).toBe("")
  })

  it("uses the last name chosen anywhere when no module is selected", () => {
    expect(chosenForModule({ "module-a": "staging" }, "prod", null)).toBe("prod")
  })

  it("does not mutate the map it was given", () => {
    const before = { "module-a": "staging" }
    rememberChoice(before, "module-b", "prod")

    expect(before).toEqual({ "module-a": "staging" })
  })
})

describe("parseEnvironmentChoices", () => {
  afterEach(() => vi.restoreAllMocks())

  it("returns an empty map when nothing is stored", () => {
    expect(parseEnvironmentChoices(null)).toEqual({})
  })

  it("reads a stored map", () => {
    expect(parseEnvironmentChoices('{"module-a":"staging","module-b":""}'))
      .toEqual({ "module-a": "staging", "module-b": "" })
  })

  it("warns and returns an empty map for a corrupt value instead of throwing", () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {})

    expect(parseEnvironmentChoices("{not json")).toEqual({})
    expect(warn).toHaveBeenCalledTimes(1)
  })

  it("drops entries that are not string values and warns", () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {})

    expect(parseEnvironmentChoices('{"module-a":"staging","module-b":3}'))
      .toEqual({ "module-a": "staging" })
    expect(warn).toHaveBeenCalledTimes(1)
  })

  it("warns and returns an empty map when the value is not an object", () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {})

    expect(parseEnvironmentChoices('["staging"]')).toEqual({})
    expect(parseEnvironmentChoices("null")).toEqual({})
    expect(warn).toHaveBeenCalledTimes(2)
  })
})
