/**
 * The MongoDB client of the dashboard. One fetcher per route under
 * /api/databases/{id}/mongo/. insertMongo, replaceMongo and deleteMongo write.
 * Filter, projection, sort and pipeline travel as strings; the server parses
 * them as JSON or mongo shell syntax.
 */

import { API } from "./utils/connection-helpers"
import { apiFetch } from "@/lib/api"
import type { MongoCollectionEntry, MongoCollectionInfo, MongoPage } from "./types"

/** The state of one lazily loaded list: the tree shows its loading, error and value. */
export type MongoLoad<T> = {
  status: "loading" | "ready" | "error"
  value?: T
  error?: string
}

/** The key of one MongoDB database in the tree: its collections load under it. */
export const mongoDbKey = (connId: string, database: string): string => `${connId}:${database}`

/** The most documents one find or aggregate page may ask for. */
export const MONGO_MAX_LIMIT = 100

const mongoPath = (connId: string, route: string) => `${API}/${connId}/mongo/${route}`

const jsonPost = (path: string, body: unknown): RequestInit => ({
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify(body),
})

export const fetchMongoDatabases = (connId: string): Promise<string[]> =>
  apiFetch<string[]>(mongoPath(connId, "databases"))

export const fetchMongoCollections = (connId: string, database: string): Promise<MongoCollectionEntry[]> =>
  apiFetch<MongoCollectionEntry[]>(`${mongoPath(connId, "collections")}?${new URLSearchParams({ database }).toString()}`)

export const fetchMongoCollectionInfo = (connId: string, database: string, collection: string): Promise<MongoCollectionInfo> =>
  apiFetch<MongoCollectionInfo>(
    `${mongoPath(connId, "collection")}?${new URLSearchParams({ database, collection }).toString()}`,
  )

export type MongoFindBody = {
  database: string
  collection: string
  filter: string | null
  projection: string | null
  sort: string | null
  skip: number
  limit: number
}

export const findMongo = (connId: string, body: MongoFindBody): Promise<MongoPage> =>
  apiFetch<MongoPage>(mongoPath(connId, "find"), jsonPost(mongoPath(connId, "find"), body))

export const countMongo = (
  connId: string,
  body: { database: string; collection: string; filter: string | null },
): Promise<{ count: number }> => apiFetch<{ count: number }>(mongoPath(connId, "count"), jsonPost(mongoPath(connId, "count"), body))

export const aggregateMongo = (
  connId: string,
  body: { database: string; collection: string; pipeline: string; limit: number },
): Promise<MongoPage> => apiFetch<MongoPage>(mongoPath(connId, "aggregate"), jsonPost(mongoPath(connId, "aggregate"), body))

type MongoTarget = { database: string; collection: string }

export type MongoWriteResult = { matched: number; affected: number }

/** The filter that names one document by its `_id`, whatever type the id has. */
export const mongoIdFilter = (id: unknown): string => JSON.stringify({ _id: { $eq: id } })

export const insertMongo = (connId: string, body: MongoTarget & { document: string }): Promise<{ inserted: number }> =>
  apiFetch<{ inserted: number }>(mongoPath(connId, "insert"), jsonPost(mongoPath(connId, "insert"), body))

/** Saves an edit; the server refuses it when the stored document is no longer `original`. */
export const replaceMongo = (
  connId: string,
  body: MongoTarget & { original: string; edited: string },
): Promise<MongoWriteResult> => apiFetch<MongoWriteResult>(mongoPath(connId, "replace"), jsonPost(mongoPath(connId, "replace"), body))

/** Deletes the one document the filter names. */
export const deleteMongo = (connId: string, body: MongoTarget & { filter: string }): Promise<MongoWriteResult> =>
  apiFetch<MongoWriteResult>(mongoPath(connId, "delete"), jsonPost(mongoPath(connId, "delete"), body))
