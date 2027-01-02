import { describe, it, expect, vi, beforeEach, afterEach } from "vitest"
import { render, screen, waitFor, fireEvent, cleanup, within } from "@testing-library/react"

import { MongoCollectionPanel, clauseOrNull, formatSize, MONGO_DEFAULT_PIPELINE } from "./components/mongo/MongoCollectionPanel"
import { mongoCell, mongoColumns, saveMongoLayout } from "./components/mongo/mongo-table"
import * as mongoClient from "@/app/dashboard/databases/mongo-client"
import type { MongoPage } from "@/app/dashboard/databases/types"

vi.mock("@/app/dashboard/databases/mongo-client", () => ({
  mongoIdFilter: (id: unknown) => JSON.stringify({ _id: { $eq: id } }),
  insertMongo: vi.fn(),
  replaceMongo: vi.fn(),
  deleteMongo: vi.fn(),
  MONGO_MAX_LIMIT: 100,
  findMongo: vi.fn(),
  countMongo: vi.fn(),
  aggregateMongo: vi.fn(),
  fetchMongoCollectionInfo: vi.fn(),
}))

const findMongo = vi.mocked(mongoClient.findMongo)
const aggregateMongo = vi.mocked(mongoClient.aggregateMongo)
const insertMongo = vi.mocked(mongoClient.insertMongo)
const replaceMongo = vi.mocked(mongoClient.replaceMongo)
const deleteMongo = vi.mocked(mongoClient.deleteMongo)
const countMongo = vi.mocked(mongoClient.countMongo)

const page = (documents: unknown[], extra: Partial<MongoPage> = {}): MongoPage => ({
  documents,
  hasMore: false,
  truncated: false,
  ...extra,
})

const renderPanel = () => render(<MongoCollectionPanel connId="m1" database="shop" collection="orders" />)

beforeEach(() => {
  // The query tests read whole documents; the table has its own tests.
  saveMongoLayout("json")
  findMongo.mockReset()
  aggregateMongo.mockReset()
  countMongo.mockReset()
  insertMongo.mockReset()
  replaceMongo.mockReset()
  deleteMongo.mockReset()
  findMongo.mockResolvedValue(page([{ _id: 1, status: "open" }]))
})

afterEach(() => {
  cleanup()
})

describe("MongoCollectionPanel documents", () => {
  it("loads page one on mount with null for every blank clause", async () => {
    renderPanel()
    await screen.findByText(/"status": "open"/)
    expect(findMongo).toHaveBeenCalledTimes(1)
    expect(findMongo).toHaveBeenCalledWith("m1", {
      database: "shop",
      collection: "orders",
      filter: null,
      projection: null,
      sort: null,
      skip: 0,
      limit: 25,
    })
  })

  it("sends typed clauses as strings and Enter in a field runs the query", async () => {
    renderPanel()
    await screen.findByText(/"status": "open"/)
    const filter = screen.getByLabelText("Filter")
    fireEvent.change(filter, { target: { value: '  {"status": "open"}  ' } })
    fireEvent.keyDown(filter, { key: "Enter" })
    await waitFor(() => expect(findMongo).toHaveBeenCalledTimes(2))
    expect(findMongo).toHaveBeenLastCalledWith("m1", expect.objectContaining({ filter: '{"status": "open"}', projection: null, sort: null, skip: 0 }))
  })

  it("pages by the documents on screen when a page is truncated, and Previous returns to the exact skip", async () => {
    findMongo.mockResolvedValueOnce(page([{ _id: 1 }, { _id: 2 }], { hasMore: true, truncated: true }))
    renderPanel()
    await screen.findByText(/"_id": 2/)
    expect(screen.getByText(/the page was cut short/)).toBeTruthy()

    findMongo.mockResolvedValueOnce(page([{ _id: 3 }], { hasMore: false }))
    fireEvent.click(screen.getByRole("button", { name: "Next" }))
    await waitFor(() => expect(findMongo).toHaveBeenCalledTimes(2))
    expect(findMongo).toHaveBeenLastCalledWith("m1", expect.objectContaining({ skip: 2, limit: 25 }))

    findMongo.mockResolvedValueOnce(page([{ _id: 1 }, { _id: 2 }], { hasMore: true, truncated: true }))
    fireEvent.click(screen.getByRole("button", { name: "Previous" }))
    await waitFor(() => expect(findMongo).toHaveBeenCalledTimes(3))
    expect(findMongo).toHaveBeenLastCalledWith("m1", expect.objectContaining({ skip: 0, limit: 25 }))
  })

  it("pages with skip by the page size when a full page is returned", async () => {
    findMongo.mockResolvedValueOnce(page(Array.from({ length: 25 }, (_, i) => ({ _id: i })), { hasMore: true }))
    renderPanel()
    await screen.findByText(/"_id": 24/)
    findMongo.mockResolvedValueOnce(page([{ _id: 25 }]))
    fireEvent.click(screen.getByRole("button", { name: "Next" }))
    await waitFor(() => expect(findMongo).toHaveBeenCalledTimes(2))
    expect(findMongo).toHaveBeenLastCalledWith("m1", expect.objectContaining({ skip: 25 }))
  })

  it("shows a server error inline", async () => {
    findMongo.mockReset()
    findMongo.mockRejectedValueOnce(new Error("filter is not valid JSON"))
    renderPanel()
    const alert = await screen.findByRole("alert")
    expect(alert.textContent).toBe("filter is not valid JSON")
  })

  it("counts the documents of the last run filter", async () => {
    countMongo.mockResolvedValueOnce({ count: 42 })
    renderPanel()
    await screen.findByText(/"status": "open"/)
    fireEvent.click(screen.getByRole("button", { name: "Count" }))
    expect(await screen.findByText("42")).toBeTruthy()
    expect(countMongo).toHaveBeenCalledWith("m1", { database: "shop", collection: "orders", filter: null })
  })

  it("lets a newer run win over an older answer that arrives late", async () => {
    let resolveOld: (value: MongoPage) => void = () => {}
    findMongo.mockReset()
    findMongo.mockImplementationOnce(() => new Promise<MongoPage>((resolve) => { resolveOld = resolve }))
    findMongo.mockResolvedValueOnce(page([{ _id: "new" }]))
    renderPanel()
    const filter = screen.getByLabelText("Filter")
    fireEvent.change(filter, { target: { value: '{"_id": "new"}' } })
    fireEvent.keyDown(filter, { key: "Enter" })
    await screen.findByText(/"_id": "new"/)
    resolveOld(page([{ _id: "old" }]))
    await Promise.resolve()
    expect(screen.queryByText(/"_id": "old"/)).toBeNull()
    expect(screen.getByText(/"_id": "new"/)).toBeTruthy()
  })
})

describe("MongoCollectionPanel aggregate", () => {
  it("sends the pipeline as a string", async () => {
    aggregateMongo.mockResolvedValueOnce(page([{ total: 3 }]))
    renderPanel()
    await screen.findByText(/"status": "open"/)
    fireEvent.click(screen.getByRole("button", { name: "Aggregate" }))
    const pipeline = screen.getByLabelText("Pipeline") as HTMLTextAreaElement
    expect(pipeline.value).toBe(MONGO_DEFAULT_PIPELINE)
    fireEvent.click(screen.getByRole("button", { name: "Run" }))
    await waitFor(() => expect(aggregateMongo).toHaveBeenCalledTimes(1))
    expect(aggregateMongo).toHaveBeenCalledWith("m1", {
      database: "shop",
      collection: "orders",
      pipeline: MONGO_DEFAULT_PIPELINE,
      limit: 25,
    })
    expect(await screen.findByText(/"total": 3/)).toBeTruthy()
  })
})

describe("MongoCollectionPanel table", () => {
  beforeEach(() => {
    window.localStorage.clear()
  })

  it("is the first layout, with one column per field and blanks for missing ones", async () => {
    findMongo.mockResolvedValueOnce(page([{ status: "open", _id: { $oid: "abc" } }, { _id: 2, total: null }]))
    renderPanel()
    await screen.findByText("abc")
    expect(screen.getAllByRole("columnheader").map((h) => h.textContent)).toEqual(["Open", "_id", "status", "total"])
    const cells = screen.getAllByRole("row").slice(1).map((r) => Array.from(r.children).slice(1).map((c) => c.textContent))
    expect(cells).toEqual([["abc", "open", ""], ["2", "", "null"]])
  })

  it("opens a row to its JSON once per click and closes it on the next page", async () => {
    findMongo.mockResolvedValueOnce(page([{ _id: 1, name: "first" }], { hasMore: true }))
    renderPanel()
    fireEvent.click(await screen.findByRole("button", { name: "Document 1 as JSON" }))
    expect(screen.getByText(/"name": "first"/)).toBeTruthy()

    findMongo.mockResolvedValueOnce(page([{ _id: 2, name: "second" }]))
    fireEvent.click(screen.getByRole("button", { name: "Next" }))
    await screen.findByText("second")
    expect(screen.queryByText(/"name": "second"/)).toBeNull()
  })

  it("switches to JSON without a new query and remembers the choice", async () => {
    renderPanel()
    await screen.findByText("open")
    fireEvent.click(screen.getByRole("button", { name: "JSON" }))
    expect(screen.getByText(/"status": "open"/)).toBeTruthy()
    expect(findMongo).toHaveBeenCalledTimes(1)
    cleanup()
    renderPanel()
    expect(await screen.findByText(/"status": "open"/)).toBeTruthy()
  })
})

describe("MongoCollectionPanel writes", () => {
  it("edits the full stored document, keeps the text when the server refuses, and reloads after a save", async () => {
    renderPanel()
    await screen.findByText(/"status": "open"/)
    const stored = { _id: 1, status: "open", hidden: true }
    findMongo.mockResolvedValueOnce(page([stored]))
    fireEvent.click(screen.getByRole("button", { name: "Edit" }))
    const editor = (await screen.findByLabelText("Document")) as HTMLTextAreaElement
    expect(findMongo).toHaveBeenLastCalledWith("m1", expect.objectContaining({ filter: '{"_id":{"$eq":1}}', projection: null, limit: 1 }))
    expect(JSON.parse(editor.value)).toEqual(stored)

    fireEvent.change(editor, { target: { value: '{"_id": 1, "status": "done"}' } })
    replaceMongo.mockRejectedValueOnce(new Error("the document was changed"))
    fireEvent.click(screen.getByRole("button", { name: "Save" }))
    expect((await screen.findByRole("alert")).textContent).toBe("the document was changed")
    expect(editor.value).toBe('{"_id": 1, "status": "done"}')

    replaceMongo.mockResolvedValueOnce({ matched: 1, affected: 1 })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))
    await waitFor(() => expect(findMongo).toHaveBeenCalledTimes(3))
    expect(replaceMongo).toHaveBeenLastCalledWith("m1", {
      database: "shop", collection: "orders", original: JSON.stringify(stored), edited: '{"_id": 1, "status": "done"}',
    })
  })

  it("inserts the typed document", async () => {
    insertMongo.mockResolvedValueOnce({ inserted: 1 })
    renderPanel()
    await screen.findByText(/"status": "open"/)
    fireEvent.click(screen.getByRole("button", { name: "Insert" }))
    fireEvent.change(await screen.findByLabelText("Document"), { target: { value: "{a: 1}" } })
    fireEvent.click(screen.getByRole("button", { name: "Save" }))
    await waitFor(() => expect(insertMongo).toHaveBeenCalledWith("m1", { database: "shop", collection: "orders", document: "{a: 1}" }))
  })

  it("deletes only after the confirmation", async () => {
    deleteMongo.mockResolvedValueOnce({ matched: 1, affected: 1 })
    renderPanel()
    await screen.findByText(/"status": "open"/)
    fireEvent.click(screen.getByRole("button", { name: "Delete" }))
    const dialog = await screen.findByRole("alertdialog")
    expect(deleteMongo).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }))
    await waitFor(() => expect(deleteMongo).toHaveBeenCalledWith("m1", { database: "shop", collection: "orders", filter: '{"_id":{"$eq":1}}' }))
  })

  it("offers no write on a read-only connection or for a document without _id", async () => {
    render(<MongoCollectionPanel connId="m1" database="shop" collection="orders" readOnly />)
    await screen.findByText(/"status": "open"/)
    for (const name of ["Insert", "Edit", "Delete"]) expect(screen.queryByRole("button", { name })).toBeNull()
    cleanup()
    findMongo.mockResolvedValueOnce(page([{ status: "bare" }]))
    renderPanel()
    await screen.findByText(/"status": "bare"/)
    expect(screen.queryByRole("button", { name: "Edit" })).toBeNull()
  })
})

describe("mongo table helpers", () => {
  it("puts _id first and keeps the first-seen order of the rest", () => {
    expect(mongoColumns([{ b: 1 }, { a: 1, _id: 1, b: 2 }])).toEqual(["_id", "b", "a"])
    expect(mongoColumns([{ total: 1 }])).toEqual(["total"])
  })

  it("unwraps Extended JSON scalars and keeps nested values as compact JSON", () => {
    const doc = {
      at: { $date: "2026-01-02T03:04:05Z" },
      old: { $date: { $numberLong: "-5000" } },
      big: { $numberLong: "9007199254740993" },
      tags: ["a", "b"],
      address: { city: "Solo" },
      off: false,
      long: "x".repeat(500),
    }
    expect(mongoCell(doc, "at")).toEqual({ kind: "value", text: "2026-01-02T03:04:05Z" })
    expect(mongoCell(doc, "old").text).toBe("-5000 ms")
    expect(mongoCell(doc, "big").text).toBe("9007199254740993")
    expect(mongoCell(doc, "tags")).toEqual({ kind: "nested", text: '["a","b"]' })
    expect(mongoCell(doc, "address")).toEqual({ kind: "nested", text: '{"city":"Solo"}' })
    expect(mongoCell(doc, "off").text).toBe("false")
    expect(mongoCell(doc, "long").text).toHaveLength(201)
    expect(mongoCell(doc, "toString").kind).toBe("missing")
  })
})

describe("mongo panel helpers", () => {
  it("turns blank clauses into null and keeps typed ones trimmed", () => {
    expect(clauseOrNull("")).toBeNull()
    expect(clauseOrNull("   ")).toBeNull()
    expect(clauseOrNull(" {\"a\": 1} ")).toBe('{"a": 1}')
  })

  it("spells a missing size as not available", () => {
    expect(formatSize(null)).toBe("not available")
    expect(formatSize(2048)).toBe("2.0 KB")
  })
})
