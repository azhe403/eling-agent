import { describe, it, expect } from "vitest"

import {
  applyDocCounts,
  esFamilyTarget,
  filterDataViews,
  esIndexLabel,
  esIndexDocs,
  esTabKey,
  filterIndicesByQuery,
  groupIndicesByDate,
  highlightParts,
  parseEsIndexDate,
  visibleIndices,
} from "./es-browser"
import type { ElasticsearchIndexInfo } from "./types"

const index = (name: string, docsCount: number | null = 0): ElasticsearchIndexInfo => ({
  name,
  health: "green",
  status: "open",
  docsCount,
  storeSizeBytes: 0,
  primaryShards: 1,
  replicas: 0,
})

describe("esIndexLabel", () => {
  it("reads the index name", () => {
    expect(esIndexLabel("orders")).toBe("orders")
  })
})

describe("esIndexDocs", () => {
  it("spells the count out", () => {
    expect(esIndexDocs(3)).toBe("3 docs")
    expect(esIndexDocs(0)).toBe("0 docs")
  })

  it("shows nothing for a withheld count: never a 0 and never a dash", () => {
    expect(esIndexDocs(null)).toBe("")
  })
})

describe("visibleIndices", () => {
  const system = index(".security-7")
  const orders = index("orders")
  const myDotted = index("my.index")

  it("hides the system indices by default", () => {
    expect(visibleIndices([system, orders], false).map((i) => i.name)).toEqual(["orders"])
  })

  it("keeps the system indices when asked", () => {
    expect(visibleIndices([system, orders], true).map((i) => i.name)).toEqual([".security-7", "orders"])
  })

  it("keeps an ordinary dotted name - only the leading dot hides", () => {
    expect(visibleIndices([myDotted], false)).toEqual([myDotted])
  })

  it("shows an empty list as empty", () => {
    expect(visibleIndices([], false)).toEqual([])
  })
})

describe("esTabKey", () => {
  it("differs for two indices of one connection", () => {
    expect(esTabKey("c1", "orders")).not.toBe(esTabKey("c1", "items"))
  })

  it("differs across connections", () => {
    expect(esTabKey("c1", "orders")).not.toBe(esTabKey("c2", "orders"))
  })
})

describe("esFamilyTarget", () => {
  it("names exactly the family's member indices, never a wildcard", () => {
    expect(esFamilyTarget([index("app-2026.12.23"), index("app-2026.12.24")])).toBe("app-2026.12.23,app-2026.12.24")
  })
})

describe("applyDocCounts", () => {
  it("fills a withheld count from the counted value and leaves the rest alone", () => {
    const withheld = index("app-2026.12.23", null)
    const known = index("app-2026.12.24", 7)
    const filled = applyDocCounts([withheld, known], { "app-2026.12.23": 5, "app-2026.12.24": 99 })
    expect(filled.map((i) => i.docsCount)).toEqual([5, 7])
  })

  it("keeps a withheld count that was not counted", () => {
    expect(applyDocCounts([index("app-2026.12.23", null)], {})[0].docsCount).toBeNull()
  })
})

describe("parseEsIndexDate", () => {
  it.each([
    ["app-1.0-error-2026.12.23", "app-1.0-error-yyyy.MM.dd", "20261223"],
    ["app-1.0-error-2026-12-23", "app-1.0-error-yyyy-MM-dd", "20261223"],
    ["app-1.0-error-20261223", "app-1.0-error-yyyyMMdd", "20261223"],
    ["app-1.0-error-2026.12", "app-1.0-error-yyyy.MM", "202612"],
    ["app-1.0-error-2026.12.23-000001", "app-1.0-error-yyyy.MM.dd-NNNNNN", "20261223"],
    ["logs-2026.12.23-000002", "logs-yyyy.MM.dd-NNNNNN", "20261223"],
  ])("reads %s as %s", (name, key, date) => {
    expect(parseEsIndexDate(name)).toMatchObject({ key, date })
  })

  it("does not read a version number as a date", () => {
    expect(parseEsIndexDate("search-7.17.0")).toBeNull()
    expect(parseEsIndexDate("tool-1.2025.1")).toBeNull()
  })

  it("rejects a month or day out of range", () => {
    expect(parseEsIndexDate("app-2026.13.01")).toBeNull()
    expect(parseEsIndexDate("app-2026.12.32")).toBeNull()
    expect(parseEsIndexDate("app-20261340")).toBeNull()
  })

  it("reads no date from a plain name", () => {
    expect(parseEsIndexDate("orders")).toBeNull()
  })
})

describe("groupIndicesByDate", () => {
  it("folds two dated indices into one group keyed by the format, newest first, with the docs summed", () => {
    const older = index("app-1.0-error-2026.12.23", 5)
    const newer = index("app-1.0-error-2026.12.24", 7)
    expect(groupIndicesByDate([older, newer])).toEqual([
      { kind: "group", key: "app-1.0-error-yyyy.MM.dd", label: "app-1.0-error-*", indices: [newer, older], docsCount: 12 },
    ])
  })

  it("never folds a family into a longer name that shares its prefix", () => {
    const plain = index("x-otel-2026.12.23")
    const traces = index("x-otel-traces-2026.12.23")
    const other = index("x-otel-traces-2026.12.24")
    const entries = groupIndicesByDate([plain, traces, other])
    const groups = entries.filter((entry) => entry.kind === "group")
    expect(groups.map((entry) => (entry.kind === "group" ? entry.key : ""))).toEqual(["x-otel-traces-yyyy.MM.dd"])
    expect(entries.filter((entry) => entry.kind === "index").map((entry) => (entry.kind === "index" ? entry.index.name : ""))).toEqual([
      "x-otel-2026.12.23",
    ])
  })

  it("keeps a lone dated index as a plain row", () => {
    const only = index("app-1.0-error-2026.12.23")
    expect(groupIndicesByDate([only])).toEqual([{ kind: "index", index: only }])
  })

  it("keeps undated indices as plain rows and orders the entries by name", () => {
    const a = index("alpha")
    const b = index("beta-2026.12.23")
    const c = index("beta-2026.12.24")
    const entries = groupIndicesByDate([b, c, a])
    expect(entries.map((e) => (e.kind === "index" ? e.index.name : e.key))).toEqual(["alpha", "beta-yyyy.MM.dd"])
  })

  it("returns an empty list for no indices", () => {
    expect(groupIndicesByDate([])).toEqual([])
  })

  it("withholds a group total when any member count is withheld", () => {
    const known = index("app-2026.12.23", 5)
    const withheld = index("app-2026.12.24", null)
    expect(groupIndicesByDate([known, withheld])).toEqual([
      { kind: "group", key: "app-yyyy.MM.dd", label: "app-*", indices: [withheld, known], docsCount: null },
    ])
  })

  it("totals a family once every member count is known", () => {
    const first = index("app-2026.12.23", null)
    const second = index("app-2026.12.24", 2)
    const filled = applyDocCounts([first, second], { "app-2026.12.23": 3 })
    expect(groupIndicesByDate(filled)).toEqual([
      { kind: "group", key: "app-yyyy.MM.dd", label: "app-*", indices: [second, filled[0]], docsCount: 5 },
    ])
  })
})

describe("filterIndicesByQuery", () => {
  const indices = [index("app-error-2026.12.23"), index("orders")]

  it("keeps every index for an empty query", () => {
    expect(filterIndicesByQuery(indices, "  ")).toEqual(indices)
  })

  it("matches a substring regardless of case", () => {
    expect(filterIndicesByQuery(indices, "ERROR").map((i) => i.name)).toEqual(["app-error-2026.12.23"])
  })
})

describe("highlightParts", () => {
  it("splits the label around each match", () => {
    expect(highlightParts("app-error-yyyy.MM.dd", "error")).toEqual([
      { text: "app-", match: false },
      { text: "error", match: true },
      { text: "-yyyy.MM.dd", match: false },
    ])
  })

  it("keeps the text's own case in the matched piece", () => {
    expect(highlightParts("Orders", "ORD")).toEqual([
      { text: "Ord", match: true },
      { text: "ers", match: false },
    ])
  })

  it("is one plain piece without a query", () => {
    expect(highlightParts("orders", "")).toEqual([{ text: "orders", match: false }])
  })
})

describe("data-view labels", () => {
  it.each([
    ["app-k8s-dev-2026.12.23", "app-k8s-dev-*"],
    ["app-k8s-dev-2026-12-23", "app-k8s-dev-*"],
    ["app-k8s-dev-20261223", "app-k8s-dev-*"],
    ["app-k8s-dev-2026.12", "app-k8s-dev-*"],
    ["app-k8s-dev-2026.12.23-000001", "app-k8s-dev-*"],
  ])("labels %s as %s", (name, label) => {
    expect(parseEsIndexDate(name)?.label).toBe(label)
  })

  it("keeps a prefix family apart from a longer name that shares its start", () => {
    const plain = index("x-otel-2026.12.23")
    const traces = index("x-otel-traces-2026.12.23")
    const tracesNext = index("x-otel-traces-2026.12.24")
    const groups = groupIndicesByDate([plain, traces, tracesNext], true).filter((entry) => entry.kind === "group")
    expect(groups.map((entry) => (entry.kind === "group" ? [entry.label, entry.indices.length] : []))).toEqual([
      ["x-otel-*", 1],
      ["x-otel-traces-*", 2],
    ])
  })
})

describe("groupIndicesByDate with foldSingles", () => {
  it("shows a lone dated index as a name-* group of one", () => {
    const only = index("app-k8s-dev-2026.12.23")
    expect(groupIndicesByDate([only], true)).toEqual([
      { kind: "group", key: "app-k8s-dev-yyyy.MM.dd", label: "app-k8s-dev-*", indices: [only], docsCount: 0 },
    ])
  })

  it("keeps an undated index a plain row even when singles fold", () => {
    const plain = index("orders")
    expect(groupIndicesByDate([plain], true)).toEqual([{ kind: "index", index: plain }])
  })
})

describe("filterDataViews", () => {
  const views = [
    { name: "Apps", pattern: "app-*,traces-app*" },
    { name: "logs-app*", pattern: "logs-app*" },
  ]

  it("keeps every view for an empty query", () => {
    expect(filterDataViews(views, "  ")).toEqual(views)
  })

  it("matches the name or the pattern, ignoring case", () => {
    expect(filterDataViews(views, "TRACES")).toEqual([views[0]])
    expect(filterDataViews(views, "logs")).toEqual([views[1]])
  })
})
