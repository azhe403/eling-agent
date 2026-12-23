import { describe, expect, it } from "vitest"

import {
  DEFAULT_MEMORY_SORT,
  memorySortUrlQuery,
  parseMemorySort,
} from "./memory-sorting"
import {
  memoryRequests,
  selectAllProjects,
  selectGlobalScope,
  selectWorkspaces,
} from "./scope"

describe("memory sort in the URL", () => {
  it("round-trips a chosen sort and keeps the default out", () => {
    const sort = { key: "type", order: "desc" } as const
    const params = new URLSearchParams(memorySortUrlQuery(sort))
    expect(parseMemorySort(params.get("sort"), params.get("order"))).toEqual(sort)
    expect(memorySortUrlQuery(DEFAULT_MEMORY_SORT)).toBe("")
  })

  it("reads a missing or unknown key as the default", () => {
    expect(parseMemorySort(null, null)).toEqual(DEFAULT_MEMORY_SORT)
    expect(parseMemorySort("bogus", "desc")).toEqual(DEFAULT_MEMORY_SORT)
  })
})

describe("memoryRequests", () => {
  it.each([
    ["all workspaces", selectAllProjects()],
    ["global", selectGlobalScope()],
    ["one workspace", selectWorkspaces(["C:\\repo"])],
  ])("asks the backend for the sort: %s", (_, scope) => {
    const filter = { type: "Fact", q: "a b" }
    const sort = { key: "created", order: "desc" } as const
    const [request] = memoryRequests(scope, "all", 7, filter, sort)
    const params = new URL(request.url, "http://localhost").searchParams
    expect(params.get("sort")).toBe("created")
    expect(params.get("order")).toBe("desc")
    expect(params.get("type")).toBe("Fact")
    expect(params.get("q")).toBe("a b")
    expect(params.get("_t")).toBe("7")
  })
})
