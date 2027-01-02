import { useEffect, useRef, useState } from "react"

import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Textarea } from "@/components/ui/textarea"
import { DeleteRowConfirmDialog } from "@/app/dashboard/databases/components/dialogs/DeleteRowConfirmDialog"
import { MongoDocumentDialog } from "@/app/dashboard/databases/components/mongo/MongoDocumentDialog"
import { MongoDocuments, MongoLayoutToggle, formatDocument, type MongoDocumentActions } from "@/app/dashboard/databases/components/mongo/MongoDocuments"
import { readMongoLayout, saveMongoLayout, type MongoLayout } from "@/app/dashboard/databases/components/mongo/mongo-table"
import {
  MONGO_MAX_LIMIT,
  aggregateMongo,
  countMongo,
  deleteMongo,
  fetchMongoCollectionInfo,
  findMongo,
  insertMongo,
  mongoIdFilter,
  replaceMongo,
  type MongoFindBody,
} from "@/app/dashboard/databases/mongo-client"
import type { MongoCollectionInfo, MongoPage } from "@/app/dashboard/databases/types"

/** The page sizes the Documents view offers. */
export const MONGO_LIMIT_OPTIONS = [25, 50, 100] as const

/** The pipeline a new Aggregate view starts with: every document, unchanged. */
export const MONGO_DEFAULT_PIPELINE = '[\n  { "$match": {} }\n]'

/** A filter, projection or sort as typed. A blank clause is sent as null, not as an empty string. */
export const clauseOrNull = (text: string): string | null => (text.trim() === "" ? null : text.trim())

/** A byte count in the largest unit that keeps it under 1024, or "not available" when the server had none. */
export const formatSize = (bytes: number | null): string => {
  if (bytes === null || !Number.isFinite(bytes) || bytes < 0) return "not available"
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(1)} GB`
}

/** The query a Documents run is made of. The clauses are the text as typed. */
export type MongoFindQuery = {
  filter: string
  projection: string
  sort: string
  limit: number
}

const EMPTY_QUERY: MongoFindQuery = { filter: "", projection: "", sort: "", limit: 25 }

/** The document in the editor: a new one, or a stored one as it was read. */
type Editing = { kind: "insert" } | { kind: "edit"; original: unknown }

type View = "documents" | "aggregate" | "info"

const VIEWS: { id: View; label: string }[] = [
  { id: "documents", label: "Documents" },
  { id: "aggregate", label: "Aggregate" },
  { id: "info", label: "Info" },
]

const messageOf = (e: unknown): string => (e instanceof Error ? e.message : String(e))

export interface MongoCollectionPanelProps {
  connId: string
  database: string
  collection: string
  /** The connection refuses writes, so the panel offers none. */
  readOnly?: boolean
}

/**
 * One MongoDB collection: its documents page by page, with insert, edit and
 * delete of one document at a time, an aggregation pipeline run on demand, and the collection's counts, indexes and sampled fields.
 */
export const MongoCollectionPanel = ({ connId, database, collection, readOnly = false }: MongoCollectionPanelProps) => {
  const [view, setView] = useState<View>("documents")
  const [layout, setLayout] = useState<MongoLayout>(readMongoLayout)

  // Documents. The draft is what the fields show; the run is the last query sent.
  const [draft, setDraft] = useState<MongoFindQuery>(EMPTY_QUERY)
  const [run, setRun] = useState<MongoFindQuery>(EMPTY_QUERY)
  const [skip, setSkip] = useState(0)
  // The skips of the pages before this one, so Previous returns to the exact page it left.
  const [skipStack, setSkipStack] = useState<number[]>([])
  const [page, setPage] = useState<MongoPage | null>(null)
  // Counts the answers shown, so a new page starts with every table row closed.
  const [findCount, setFindCount] = useState(0)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [count, setCount] = useState<{ filter: string; total: number } | null>(null)
  const [countLoading, setCountLoading] = useState(false)
  const [countError, setCountError] = useState<string | null>(null)

  // Writes, one document at a time
  const [editing, setEditing] = useState<Editing | null>(null)
  const [deleting, setDeleting] = useState<{ id: unknown } | null>(null)
  const [mutating, setMutating] = useState(false)
  const [writeError, setWriteError] = useState<string | null>(null)

  // Aggregate
  const [pipeline, setPipeline] = useState(MONGO_DEFAULT_PIPELINE)
  const [aggPage, setAggPage] = useState<MongoPage | null>(null)
  const [aggCount, setAggCount] = useState(0)
  const [aggLoading, setAggLoading] = useState(false)
  const [aggError, setAggError] = useState<string | null>(null)

  // Info
  const [info, setInfo] = useState<MongoCollectionInfo | null>(null)
  const [infoLoading, setInfoLoading] = useState(false)
  const [infoError, setInfoError] = useState<string | null>(null)

  // Each request takes a number; only the newest one may write its answer.
  const findSeq = useRef(0)
  const countSeq = useRef(0)
  const aggSeq = useRef(0)
  const infoSeq = useRef(0)

  const fetchPage = async (query: MongoFindQuery, at: number) => {
    const seq = ++findSeq.current
    setLoading(true)
    setError(null)
    const body: MongoFindBody = {
      database,
      collection,
      filter: clauseOrNull(query.filter),
      projection: clauseOrNull(query.projection),
      sort: clauseOrNull(query.sort),
      skip: at,
      limit: query.limit,
    }
    try {
      const result = await findMongo(connId, body)
      if (seq !== findSeq.current) return
      setPage(result)
      setFindCount((n) => n + 1)
    } catch (e: unknown) {
      if (seq !== findSeq.current) return
      setPage(null)
      setError(messageOf(e))
    } finally {
      if (seq === findSeq.current) setLoading(false)
    }
  }

  /** Runs a query from its first page. Paging, the stack and the count follow this run. */
  const runQuery = (query: MongoFindQuery) => {
    setRun(query)
    setSkip(0)
    setSkipStack([])
    void fetchPage(query, 0)
  }

  const nextPage = () => {
    if (!page?.hasMore || loading) return
    // The next page starts after the documents on screen, not after a full limit:
    // the server may cut a page short when it truncates.
    const following = skip + page.documents.length
    setSkipStack((stack) => [...stack, skip])
    setSkip(following)
    void fetchPage(run, following)
  }

  const previousPage = () => {
    if (skipStack.length === 0 || loading) return
    const before = skipStack[skipStack.length - 1]
    setSkipStack((stack) => stack.slice(0, -1))
    setSkip(before)
    void fetchPage(run, before)
  }

  /** The limit applies at once, from the first page, to the last run query. */
  const changeLimit = (limit: number) => {
    setDraft((d) => ({ ...d, limit }))
    runQuery({ ...run, limit })
  }

  const countDocuments = async () => {
    const seq = ++countSeq.current
    const filter = clauseOrNull(run.filter)
    setCountLoading(true)
    setCountError(null)
    try {
      const result = await countMongo(connId, { database, collection, filter })
      if (seq !== countSeq.current) return
      setCount({ filter: filter ?? "", total: result.count })
    } catch (e: unknown) {
      if (seq !== countSeq.current) return
      setCountError(messageOf(e))
    } finally {
      if (seq === countSeq.current) setCountLoading(false)
    }
  }

  const openEditor = async (id: unknown) => {
    setWriteError(null)
    try {
      // Read again in full: the page may be old, and a projection may have left fields out.
      const found = await findMongo(connId, {
        database, collection, filter: mongoIdFilter(id), projection: null, sort: null, skip: 0, limit: 1,
      })
      if (found.documents.length === 0) setWriteError("The document no longer exists.")
      else setEditing({ kind: "edit", original: found.documents[0] })
    } catch (e: unknown) {
      setWriteError(messageOf(e))
    }
  }

  /** The page on screen again, and no total: the old one may be wrong now. */
  const reloadAfterWrite = () => {
    setCount(null)
    void fetchPage(run, skip)
  }

  const saveDocument = async (text: string) => {
    if (editing?.kind === "edit") {
      await replaceMongo(connId, { database, collection, original: JSON.stringify(editing.original), edited: text })
    } else {
      await insertMongo(connId, { database, collection, document: text })
    }
    setEditing(null)
    reloadAfterWrite()
  }

  const confirmDelete = async () => {
    if (!deleting) return
    setMutating(true)
    setWriteError(null)
    try {
      const result = await deleteMongo(connId, { database, collection, filter: mongoIdFilter(deleting.id) })
      if (result.affected === 0) setWriteError("The document was already gone.")
      reloadAfterWrite()
    } catch (e: unknown) {
      setWriteError(messageOf(e))
    } finally {
      setMutating(false)
      setDeleting(null)
    }
  }

  const documentActions: MongoDocumentActions | undefined = readOnly
    ? undefined
    : {
        onEdit: (id) => { void openEditor(id) },
        onDelete: (id) => { setWriteError(null); setDeleting({ id }) },
      }

  const runAggregate = async () => {
    const seq = ++aggSeq.current
    setAggLoading(true)
    setAggError(null)
    try {
      const result = await aggregateMongo(connId, { database, collection, pipeline, limit: draft.limit })
      if (seq !== aggSeq.current) return
      setAggPage(result)
      setAggCount((n) => n + 1)
    } catch (e: unknown) {
      if (seq !== aggSeq.current) return
      setAggPage(null)
      setAggError(messageOf(e))
    } finally {
      if (seq === aggSeq.current) setAggLoading(false)
    }
  }

  const loadInfo = async () => {
    const seq = ++infoSeq.current
    setInfoLoading(true)
    setInfoError(null)
    try {
      const result = await fetchMongoCollectionInfo(connId, database, collection)
      if (seq !== infoSeq.current) return
      setInfo(result)
    } catch (e: unknown) {
      if (seq !== infoSeq.current) return
      setInfo(null)
      setInfoError(messageOf(e))
    } finally {
      if (seq === infoSeq.current) setInfoLoading(false)
    }
  }

  const chooseLayout = (next: MongoLayout) => {
    setLayout(next)
    saveMongoLayout(next)
  }

  const chooseView = (next: View) => {
    setView(next)
    if (next === "info") void loadInfo()
  }

  // Page one loads on mount. The panel is keyed by its tab, so it never reloads for another collection.
  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading page one on mount is the panel's first read.
    runQuery(EMPTY_QUERY)
    const seqs = [findSeq, countSeq, aggSeq, infoSeq]
    return () => {
      // A late answer after unmount must not write to a panel that is gone.
      for (const seq of seqs) seq.current++
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- runs once per mount; the panel is keyed by its tab.
  }, [])

  const pageNumber = skipStack.length + 1
  const shownFrom = page && page.documents.length > 0 ? skip + 1 : 0
  const shownTo = page ? skip + page.documents.length : 0
  const countForRun = count !== null && count.filter === (clauseOrNull(run.filter) ?? "") ? count : null
  const onEnter = (e: React.KeyboardEvent) => {
    if (e.key === "Enter") runQuery(draft)
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2 border-b pb-2">
        <div className="min-w-0">
          <div className="truncate font-medium">{collection}</div>
          <div className="truncate text-xs text-muted-foreground">{database}</div>
        </div>
        <div className="ml-auto flex gap-1">
          {VIEWS.map((v) => (
            <Button
              key={v.id}
              size="sm"
              variant={view === v.id ? "default" : "outline"}
              aria-pressed={view === v.id}
              onClick={() => chooseView(v.id)}
            >
              {v.label}
            </Button>
          ))}
        </div>
      </div>

      {view === "documents" ? (
        <div className="flex min-h-0 flex-1 flex-col gap-2">
          <div className="grid gap-2 md:grid-cols-3">
            <Input
              aria-label="Filter"
              placeholder='Filter, e.g. {"status": "open"}'
              className="font-mono text-xs"
              value={draft.filter}
              onChange={(e) => setDraft((d) => ({ ...d, filter: e.target.value }))}
              onKeyDown={onEnter}
            />
            <Input
              aria-label="Projection"
              placeholder='Projection, e.g. {"name": 1}'
              className="font-mono text-xs"
              value={draft.projection}
              onChange={(e) => setDraft((d) => ({ ...d, projection: e.target.value }))}
              onKeyDown={onEnter}
            />
            <Input
              aria-label="Sort"
              placeholder='Sort, e.g. {"createdAt": -1}'
              className="font-mono text-xs"
              value={draft.sort}
              onChange={(e) => setDraft((d) => ({ ...d, sort: e.target.value }))}
              onKeyDown={onEnter}
            />
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button size="sm" onClick={() => runQuery(draft)} disabled={loading}>
              Run
            </Button>
            <Button size="sm" variant="outline" onClick={() => { void countDocuments() }} disabled={countLoading}>
              Count
            </Button>
            {readOnly ? null : (
              <Button size="sm" variant="outline" onClick={() => setEditing({ kind: "insert" })}>
                Insert
              </Button>
            )}
            <Select value={String(draft.limit)} onValueChange={(val) => { if (val) changeLimit(Number(val)) }}>
              <SelectTrigger size="sm" aria-label="Documents per page">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {MONGO_LIMIT_OPTIONS.map((n) => (
                  <SelectItem key={n} value={String(n)}>
                    {n} per page
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <MongoLayoutToggle layout={layout} onChange={chooseLayout} />
            <div className="ml-auto flex items-center gap-2 text-xs text-muted-foreground">
              <Button size="sm" variant="outline" onClick={previousPage} disabled={loading || skipStack.length === 0}>
                Previous
              </Button>
              <span className="tabular-nums">
                Page {pageNumber}
                {page ? `, ${shownFrom}–${shownTo}` : ""}
              </span>
              <Button size="sm" variant="outline" onClick={nextPage} disabled={loading || !page?.hasMore}>
                Next
              </Button>
            </div>
          </div>

          {countForRun ? (
            <p className="text-xs text-muted-foreground">
              Total for the last run filter: <span className="font-medium tabular-nums text-foreground">{countForRun.total}</span>
            </p>
          ) : null}
          {countError ? <p role="alert" className="text-xs text-destructive">{countError}</p> : null}
          {writeError ? <p role="alert" className="text-sm text-destructive">{writeError}</p> : null}
          {error ? <p role="alert" className="text-sm text-destructive">{error}</p> : null}
          {loading ? <p className="text-xs text-muted-foreground">Loading…</p> : null}
          {page?.truncated ? (
            <p className="text-xs text-amber-700 dark:text-amber-400">
              These documents are large, so the page was cut short. Next continues after the last one shown.
            </p>
          ) : null}

          {page && page.documents.length === 0 && !loading ? (
            <p className="text-sm text-muted-foreground">No documents match.</p>
          ) : null}
          <MongoDocuments key={findCount} documents={page?.documents ?? []} layout={layout} actions={documentActions} />
        </div>
      ) : null}

      {view === "aggregate" ? (
        <div className="flex min-h-0 flex-1 flex-col gap-2">
          <Textarea
            aria-label="Pipeline"
            className="min-h-32 font-mono text-xs"
            value={pipeline}
            onChange={(e) => setPipeline(e.target.value)}
          />
          <p className="text-xs text-muted-foreground">
            Read only: $out, $merge and server-side JavaScript are refused. Results stop at the page limit of{" "}
            {draft.limit} (at most {MONGO_MAX_LIMIT}).
          </p>
          <div className="flex items-center gap-2">
            <Button size="sm" onClick={() => { void runAggregate() }} disabled={aggLoading}>
              Run
            </Button>
            <MongoLayoutToggle layout={layout} onChange={chooseLayout} />
            {aggLoading ? <span className="text-xs text-muted-foreground">Running…</span> : null}
          </div>
          {aggError ? <p role="alert" className="text-sm text-destructive">{aggError}</p> : null}
          {aggPage?.truncated ? (
            <p className="text-xs text-amber-700 dark:text-amber-400">
              These documents are large, so the result was cut short. Narrow it with $project or $limit.
            </p>
          ) : null}
          {aggPage && aggPage.documents.length === 0 ? <p className="text-sm text-muted-foreground">No results.</p> : null}
          <MongoDocuments key={aggCount} documents={aggPage?.documents ?? []} layout={layout} />
        </div>
      ) : null}

      {view === "info" ? (
        <div className="min-h-0 flex-1 space-y-3 overflow-auto text-sm">
          <div className="flex items-center gap-2">
            <Button size="sm" variant="outline" onClick={() => { void loadInfo() }} disabled={infoLoading}>
              Refresh
            </Button>
            {infoLoading ? <span className="text-xs text-muted-foreground">Loading…</span> : null}
          </div>
          {infoError ? <p role="alert" className="text-sm text-destructive">{infoError}</p> : null}
          {info ? (
            <>
              <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-1 text-xs">
                <dt className="text-muted-foreground">Documents</dt>
                <dd className="tabular-nums">{info.documentCount ?? "not available"}</dd>
                <dt className="text-muted-foreground">Data size</dt>
                <dd className="tabular-nums">{formatSize(info.sizeBytes)}</dd>
                <dt className="text-muted-foreground">Storage size</dt>
                <dd className="tabular-nums">{formatSize(info.storageSizeBytes)}</dd>
              </dl>

              <div className="space-y-1">
                <h3 className="text-xs font-medium text-muted-foreground">Indexes ({info.indexes.length})</h3>
                <pre className="overflow-x-auto rounded-md border bg-muted/30 p-2 font-mono text-xs leading-relaxed">
                  {JSON.stringify(info.indexes, null, 2)}
                </pre>
              </div>

              <div className="space-y-1">
                <h3 className="text-xs font-medium text-muted-foreground">
                  Fields, from {info.sampledDocuments} sampled {info.sampledDocuments === 1 ? "document" : "documents"}
                </h3>
                {info.fields.length === 0 ? (
                  <p className="text-xs text-muted-foreground">No fields were sampled.</p>
                ) : (
                  <ul className="divide-y rounded-md border text-xs">
                    {info.fields.map((f) => (
                      <li key={f.path} className="flex flex-wrap items-center gap-2 px-2 py-1">
                        <span className="font-mono">{f.path}</span>
                        {f.types.map((t) => (
                          <Badge key={t} variant="outline">{t}</Badge>
                        ))}
                        <span className="ml-auto tabular-nums text-muted-foreground">
                          in {f.seenIn} of {info.sampledDocuments}
                        </span>
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            </>
          ) : null}
        </div>
      ) : null}

      {editing ? (
        <MongoDocumentDialog
          title={editing.kind === "edit" ? "Edit document" : "Insert document"}
          description={
            editing.kind === "edit"
              ? "Saving is refused if the document was changed after it was opened here."
              : `One document for ${database}.${collection}. Without an _id, it gets a new ObjectId.`
          }
          initial={editing.kind === "edit" ? formatDocument(editing.original) : "{\n  \n}"}
          onSave={saveDocument}
          onClose={() => setEditing(null)}
        />
      ) : null}
      <DeleteRowConfirmDialog
        open={deleting !== null}
        tableName={collection}
        noun="document"
        mutating={mutating}
        onConfirm={() => { void confirmDelete() }}
        onCancel={() => setDeleting(null)}
      />
    </div>
  )
}
