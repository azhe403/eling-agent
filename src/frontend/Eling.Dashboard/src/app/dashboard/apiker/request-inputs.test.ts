import { describe, expect, it } from "vitest"

import { buildRun, emptyInputs, missingPathParams, parseTemplate, previewUrl } from "./request-inputs"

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
