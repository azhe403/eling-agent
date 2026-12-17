import { describe, expect, it } from "vitest"

import { buildRun, emptyInputs, isQueryOn, missingPathParams, parameterType, parseStoredInputs, parseTemplate, previewUrl, pruneInputs, removeQueryParam, renameQueryParam, serializeInputs, setAllQueryOn, tabInputs } from "./request-inputs"

const spec = "/v1/items/{item_id}?verbose={{verbose}}&fixed=1"

describe("tabInputs", () => {
  it("seeds a new tab from the stored step's body type and form fields", () => {
    const step = {
      method: "POST",
      pathOrUrl: "https://x/api",
      body: null,
      bodyType: "multipart" as const,
      formFields: [
        { name: "name", value: "value" },
        { name: "file", value: "a.txt", isFile: true },
      ],
    }

    const inputs = tabInputs({}, "tab-1", step)

    expect(inputs?.bodyType).toBe("multipart")
    expect(inputs?.formFields).toEqual([
      { name: "name", value: "value", enabled: true, isFile: false },
      { name: "file", value: "a.txt", enabled: true, isFile: true },
    ])
  })

  it("keeps the inputs already remembered for the tab", () => {
    const remembered = { ...emptyInputs(null), body: "kept" }
    expect(tabInputs({ "tab-1": remembered }, "tab-1", { method: "POST", pathOrUrl: "/x", body: "stored" })?.body)
      .toBe("kept")
  })

  it("is null without a step", () => {
    expect(tabInputs({}, "tab-1", null)).toBeNull()
  })
})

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

  it("encodes filled values", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "a b" }, query: { verbose: "true" } }
    expect(previewUrl(spec, inputs)).toBe("/v1/items/a%20b?verbose=true&fixed=1")
  })
})

describe("missingPathParams", () => {
  it("lists parameters that are blank", () => {
    expect(missingPathParams("/a/{x}/{y}", { ...emptyInputs(null), path: { x: "1", y: "  " } })).toEqual(["y"])
  })
})

describe("buildRun", () => {
  it("sends path values as variables and filled query values as query", () => {
    const inputs = { ...emptyInputs(null), path: { item_id: "7" }, query: { verbose: "true" } }
    expect(buildRun(spec, inputs, false, null)).toEqual({
      variables: { item_id: "7" },
      query: { verbose: "true" },
      body: null,
      bodyType: null,
      formFields: [],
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
    const inputs = { ...emptyInputs(null), path: { item_id: "7" }, query: { verbose: "true" }, queryOff: { verbose: true }, body: "{}" }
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

  it("fills a field an older entry did not have, and drops one it no longer has", () => {
    const restored = parseStoredInputs(JSON.stringify({ "req-1": { path: { a: "1" }, extra: "b=2", body: "" } }))
    expect(restored["req-1"]).toEqual({ path: { a: "1" }, query: {}, queryOff: {}, queryDesc: {}, body: "", bodyType: null, formFields: [] })
  })

  it("drops an entry that is not an object", () => {
    expect(parseStoredInputs(JSON.stringify({ "req-1": null, "req-2": { body: "x" } }))).toEqual({
      "req-2": { path: {}, query: {}, queryOff: {}, queryDesc: {}, body: "x", bodyType: null, formFields: [] },
    })
  })
})

describe("switching a query parameter off", () => {  it("is on by default", () => {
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

describe("parameters added by hand", () => {
  it("reads a value's type for the table", () => {
    expect(parameterType("10")).toBe("integer")
    expect(parameterType("true")).toBe("boolean")
    expect(parameterType("")).toBe("string")
    expect(parameterType("abc")).toBe("string")
  })

  it("sends extras after the template's own in the preview and the run", () => {
    const inputs = { ...emptyInputs(null), query: { verbose: "true", search: "a b", page: "2" } }
    expect(previewUrl(spec, inputs)).toBe(
      "/v1/items/{item_id}?verbose=true&fixed=1&search=a%20b&page=2")
    expect(buildRun(spec, inputs, false, null).query).toEqual({ verbose: "true", search: "a b", page: "2" })
  })

  it("leaves a switched-off or empty extra out", () => {
    const off = { ...emptyInputs(null), query: { page: "2" }, queryOff: { page: true } }
    const empty = { ...emptyInputs(null), query: { page: "" } }
    expect(previewUrl(spec, off)).toBe("/v1/items/{item_id}?fixed=1")
    expect(buildRun(spec, off, false, null).query).toEqual({})
    expect(previewUrl(spec, empty)).toBe("/v1/items/{item_id}?fixed=1")
  })

  it("renames an extra with its value, switch and description, refusing a taken name", () => {
    const inputs = {
      ...emptyInputs(null),
      query: { page: "2", offset: "5" },
      queryOff: { page: true },
      queryDesc: { page: "page number" },
    }
    const renamed = renameQueryParam(inputs, "page", "cursor")
    expect(renamed.query).toEqual({ offset: "5", cursor: "2" })
    expect(renamed.queryOff).toEqual({ cursor: true })
    expect(renamed.queryDesc).toEqual({ cursor: "page number" })
    expect(renameQueryParam(inputs, "page", "offset")).toBe(inputs)
    expect(renameQueryParam(inputs, "page", "  ")).toBe(inputs)
  })

  it("removes an extra with its switch and description", () => {
    const inputs = {
      ...emptyInputs(null),
      query: { page: "2" },
      queryOff: { page: true },
      queryDesc: { page: "page number" },
    }
    expect(removeQueryParam(inputs, "page")).toEqual(emptyInputs(null))
  })
})

describe("check/uncheck all", () => {
  it("switches every named parameter off and back on, keeping other names", () => {
    const inputs = { ...emptyInputs(null), queryOff: { elsewhere: true } }
    const off = setAllQueryOn(inputs, ["verbose", "page"], false)
    expect(off.queryOff).toEqual({ elsewhere: true, verbose: true, page: true })
    const on = setAllQueryOn(off, ["verbose", "page"], true)
    expect(on.queryOff).toEqual({ elsewhere: true })
  })
})

describe("form body inputs", () => {
  it("round-trips the body type and rows through storage", () => {
    const inputs = {
      ...emptyInputs(null),
      bodyType: "multipart" as const,
      formFields: [
        { name: "title", value: "hello", enabled: true, isFile: false },
        { name: "upload", value: "C:/tmp/a.txt", enabled: false, isFile: true },
      ],
    }

    const stored = parseStoredInputs(serializeInputs({ tab1: inputs }))

    expect(stored.tab1).toEqual(inputs)
  })

  it("drops malformed rows and unknown body types", () => {
    const stored = parseStoredInputs(JSON.stringify({
      tab1: { bodyType: "graphql", formFields: [{ name: "a", value: "1" }, { value: "no name" }, "x"] },
    }))

    expect(stored.tab1.bodyType).toBeNull()
    expect(stored.tab1.formFields).toEqual([{ name: "a", value: "1", enabled: true, isFile: false }])
  })

  it("seeds the inputs from the stored step", () => {
    const inputs = emptyInputs("raw", { bodyType: "urlencoded", formFields: [{ name: "a", value: "1" }] })

    expect(inputs.body).toBe("raw")
    expect(inputs.bodyType).toBe("urlencoded")
    expect(inputs.formFields).toEqual([{ name: "a", value: "1", enabled: true, isFile: false }])
  })

  it("buildRun passes the type and rows", () => {
    const inputs = {
      ...emptyInputs(null),
      bodyType: "urlencoded" as const,
      formFields: [{ name: "a", value: "1", enabled: true, isFile: false }],
    }

    expect(buildRun(spec, inputs, true, null)).toMatchObject({
      bodyType: "urlencoded",
      formFields: inputs.formFields,
    })
  })

  it("sends every form row exactly as edited, disabled and file rows included", () => {
    const inputs = {
      ...emptyInputs("stored-body"),
      bodyType: "multipart" as const,
      formFields: [
        { name: "title", value: "hello", enabled: true, isFile: false },
        { name: "off", value: "x", enabled: false, isFile: false },
        { name: "upload", value: "C:/tmp/a.txt", enabled: true, isFile: true },
      ],
    }

    expect(buildRun("/x", inputs, true, "stored-body")).toEqual({
      variables: {},
      query: {},
      body: "stored-body",
      bodyType: "multipart",
      formFields: inputs.formFields,
    })
  })
})

describe("pruneInputs", () => {
  it("drops the inputs of tabs that are gone", () => {
    const kept = { ...emptyInputs(null), body: "kept" }
    const pruned = pruneInputs({ "tab-1": kept, "tab-2": emptyInputs(null) }, new Set(["tab-1"]))

    expect(Object.keys(pruned)).toEqual(["tab-1"])
    expect(pruned["tab-1"]).toBe(kept)
  })

  it("returns the same object while every tab is open", () => {
    const inputs = { "tab-1": emptyInputs(null) }

    expect(pruneInputs(inputs, new Set(["tab-1", "tab-2"]))).toBe(inputs)
  })
})
