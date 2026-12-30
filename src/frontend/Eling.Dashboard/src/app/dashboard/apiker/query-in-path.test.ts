import { describe, expect, it } from "vitest"

import type { ApikerPathView } from "./apiker-client"
import { draftRequest, literalParams, pathOnly, removeRow, replaceRow, rowsRequest } from "./query-in-path"

const view: ApikerPathView = {
  pathOrUrl: "/items?id={{id}}&page=2",
  path: "/items",
  params: [
    { name: "id", value: "{{id}}", isPlaceholder: true },
    { name: "page", value: "2", isPlaceholder: false },
  ],
}

describe("query-in-path helpers", () => {
  it("keeps only the literal rows", () => {
    expect(literalParams(view.params).map((p) => p.name)).toEqual(["page"])
  })

  it("strips the query from a text", () => {
    expect(pathOnly("/items?page=2")).toBe("/items")
    expect(pathOnly("/items")).toBe("/items")
  })

  it("sends a draft as full text under keep", () => {
    expect(draftRequest("/items?x=1", "keep", view)).toEqual({ pathOrUrl: "/items?x=1" })
  })

  it("sends a bare draft with the existing rows under fields", () => {
    expect(draftRequest("/orders", "fields", view)).toEqual({ path: "/orders", params: view.params })
  })

  it("sends a draft that has its own query as full text under fields", () => {
    expect(draftRequest("/orders?a=1", "fields", view)).toEqual({ pathOrUrl: "/orders?a=1" })
  })

  it("recomposes row edits from the query-free path", () => {
    const next = replaceRow(view.params, 1, { value: "3" })
    expect(rowsRequest(view, next)).toEqual({ path: "/items", params: next })
    expect(next[1]).toEqual({ name: "page", value: "3", isPlaceholder: false })
    expect(next[0]).toBe(view.params[0])
  })

  it("removes a row by index", () => {
    expect(removeRow(view.params, 1).map((p) => p.name)).toEqual(["id"])
  })
})
