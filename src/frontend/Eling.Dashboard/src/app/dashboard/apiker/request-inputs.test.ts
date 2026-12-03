import { describe, expect, it } from "vitest"

import { buildRun, emptyInputs, isQueryOn, missingPathParams, parseStoredInputs, parseTemplate, previewUrl, serializeInputs } from "./request-inputs"

const spec = "/v1/items/{item_id}?verbose={{verbose}}&fixed=1"

describe("parseTemplate", () => {
  it("finds path parameters and optional query parameters", () => {
    expect(parseTemplate(spec)).toEqual({
      pathParams: ["item_id"],
      queryParams: [{ label: "verbose", key: "verbose" }],
    })
  })

  it("does not read a double-braced variable in the path as a path parameter", () => {
    expect(parseTemplate("/v1/{{tenant}}/x").pathParams).toEqual([])
  })

  it("keeps the label and the placeholder name apart", () => {
    expect(parseTemplate("/s?q={{term}}").queryParams).toEqual([{ label: "q", key: "term" }])
  })
})

describe("previewUrl", () => {
  it("leaves unfilled path parameters visible and drops unfilled query parameters", () => {
    expect(previewUrl(spec, emptyInputs(null))).toBe("/v1/items/{item_id}?fixed=1")
  })

  it("encodes filled values and appends the extra query", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "a b" }, query: { verbose: "true" }, extra: "x=1&y=a b" }
    expect(previewUrl(spec, inputs)).toBe("/v1/items/a%20b?verbose=true&fixed=1&x=1&y=a%20b")
  })
})

describe("missingPathParams", () => {
  it("lists parameters that are blank", () => {
    expect(missingPathParams("/a/{x}/{y}", { ...emptyInputs(null), path: { x: "1", y: "  " } })).toEqual(["y"])
  })
})

describe("buildRun", () => {
  it("sends path values as variables and filled query values as query", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "7" }, query: { verbose: "" }, extra: "a=1&bad&b=x=y" }
    expect(buildRun(spec, inputs, false, null)).toEqual({
      variables: { item_id: "7" },
      query: { a: "1", bad: "", b: "x=y" },
      body: null,
    })
  })

  it("starts the body from the stored one and sends an emptied body as empty", () => {
    expect(emptyInputs("{}").body).toBe("{}")
    expect(buildRun("/x", { ...emptyInputs("{}"), body: "" }, true, "{}").body).toBe("")
    expect(buildRun("/x", emptyInputs(null), true, null).body).toBeNull()
  })
})

describe("remembering the inputs", () => {
  it("round-trips every field", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "7" }, query: { verbose: "true" }, queryOff: { verbose: true }, extra: "a=1", body: "{}" }
    const restored = parseStoredInputs(serializeInputs({ "req-1": inputs }))
    expect(restored).toEqual({ "req-1": inputs })
  })

  it("stores nothing when no tab has been typed in", () => {
    expect(serializeInputs({})).toBeNull()
  })

  it("reads a bare address, a broken blob and a wrong shape as empty", () => {
    expect(parseStoredInputs(null)).toEqual({})
    expect(parseStoredInputs("not json")).toEqual({})
    expect(parseStoredInputs("[1,2]")).toEqual({})
  })

  it("fills a field an older entry did not have", () => {
    const restored = parseStoredInputs(JSON.stringify({ "req-1": { path: { a: "1" }, extra: "b=2", body: "" } }))
    expect(restored["req-1"]).toEqual({ path: { a: "1" }, query: {}, queryOff: {}, extra: "b=2", body: "" })
  })

  it("drops an entry that is not an object", () => {
    expect(parseStoredInputs(JSON.stringify({ "req-1": null, "req-2": { body: "x" } }))).toEqual({
      "req-2": { path: {}, query: {}, queryOff: {}, extra: "", body: "x" },
    })
  })
})

describe("switching a query parameter off", () => {
  it("is on by default", () => {
    expect(isQueryOn(emptyInputs(null), "verbose")).toBe(true)
  })

  it("keeps the typed value but leaves it out of the preview and the run", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "7" }, query: { verbose: "true" }, queryOff: { verbose: true } }
    expect(previewUrl(spec, inputs)).toBe("/v1/items/7?fixed=1")
    expect(buildRun(spec, inputs, false, null).query).toEqual({})
  })

  it("sends it again once switched back on, without retyping the value", () => {
    const off = { ...emptyInputs(null), query: { verbose: "true" }, queryOff: { verbose: true } }
    const backOn = { ...off, queryOff: {} }
    expect(isQueryOn(backOn, "verbose")).toBe(true)
    expect(previewUrl(spec, backOn)).toBe("/v1/items/{item_id}?verbose=true&fixed=1")
    expect(buildRun(spec, backOn, false, null).query).toEqual({ verbose: "true" })
  })

  it("leaves the fixed, non-placeholder pairs alone", () => {
    const inputs = { ...emptyInputs(null), queryOff: { verbose: true } }
    expect(previewUrl(spec, inputs)).toBe("/v1/items/{item_id}?fixed=1")
  })
})
