import { useState } from "react"

import { Card, CardHeader, CardTitle, CardContent } from "@/components/ui/card"
import { Loader2, ArrowUp, ArrowDown } from "lucide-react"
import { DbConn, DbTab, ElasticsearchDataView, SchemaInfo, RedisDbInfo, ElasticsearchIndexInfo, EsInspect } from "@/app/dashboard/databases/types"
import { isRedisTab, isElasticsearchIndexTab, isRabbitMqVhostTab, isMongoCollectionTab } from "@/app/dashboard/databases/db-tabs"
import type { RabbitMqTree, MongoCollectionEntry } from "@/app/dashboard/databases/types"
import { mongoDbKey, type MongoLoad } from "@/app/dashboard/databases/mongo-client"
import { CONN_SORT_KEYS, CONN_SORT_COPY, type ConnSortKey, type ConnSortOrder } from "@/app/dashboard/databases/conn-sorting"
import { dbRowLabel, dbRowCount, dbRowAsOf, visibleRedisDbs } from "@/app/dashboard/databases/redis-browser"
import { Input } from "@/components/ui/input"
import {
  applyDocCounts,
  filterDataViews,
  esFamilyTarget,
  esIndexDocs,
  esIndexLabel,
  filterIndicesByQuery,
  groupIndicesByDate,
  highlightParts,
  visibleIndices,
  type EsIndexEntry,
} from "@/app/dashboard/databases/es-browser"
import {
  CONN_GROUP_COPY,
  CONN_GROUP_MODES,
  flattenGroups,
  groupConnections,
  type ConnGroupMode,
} from "@/app/dashboard/databases/utils/conn-grouping"

export interface ConnectionTreeProps {
  conns: DbConn[]
  expandedConns: Set<string>
  expandedDbs: Set<string>
  connSchemas: Record<string, SchemaInfo>
  dbSchemas: Record<string, SchemaInfo>
  redisDbs: Record<string, RedisDbInfo[]>
  esIndices: Record<string, ElasticsearchIndexInfo[]>
  /** The connections with the ".system indices" toggle on: the tree shows the system indices of theirs. */
  esSystemVisible: Set<string>
  /** Whether Elasticsearch indices are folded into one row per date family. */
  /** The document counts each connection's opened families read, by connection and index. */
  esDocCounts: Record<string, Record<string, number>>
  /** Counts the named indices of one opened family; the page keeps the answer. */
  onLoadEsCounts: (connId: string, names: string[]) => void
  isEsGrouped: (conn: DbConn) => boolean
  onToggleEsGroupByDate: (conn: DbConn) => void
  activeTable: DbTab | null
  connSort: ConnSortKey
  connOrder: ConnSortOrder
  connGroup: ConnGroupMode
  onConnGroupChange: (mode: ConnGroupMode) => void
  loading: boolean
  isFading: boolean
  /** The countdown a schema read shows while it retries, or null. */
  retryLabel: (key: string) => string | null
  onSortChange: (sort: ConnSortKey) => void
  onOrderChange: (order: ConnSortOrder) => void
  onToggleConn: (id: string) => void
  onToggleRedisConn: (id: string) => void
  onToggleEsConn: (id: string) => void
  onToggleEsSystem: (connId: string) => void
  onToggleDb: (connId: string, database: string) => void
  onSelectTreeTable: (connId: string, table: string, database?: string | null) => void
  onOpenRedisDb: (connId: string, dbIndex: number) => void
  onOpenEsIndex: (connId: string, index: string) => void
  rmqTree: Record<string, RabbitMqTree>
  onToggleRabbitMqConn: (connId: string) => void
  onOpenRabbitMqVhost: (connId: string, vhost: string) => void
  /** MongoDB: each connection's database list, and each opened database's collections by mongoDbKey. */
  mongoDbs: Record<string, MongoLoad<string[]>>
  mongoCollections: Record<string, MongoLoad<MongoCollectionEntry[]>>
  /** The databases the tree has opened, by mongoDbKey. */
  mongoOpenDbs: Set<string>
  onToggleMongoConn: (connId: string) => void
  onRetryMongoConn: (connId: string) => void
  onToggleMongoDb: (connId: string, database: string) => void
  onOpenMongoCollection: (connId: string, database: string, collection: string) => void
  /** Called when an ES index should be opened in split-view (like Redis inspect). */
  onEsInspectChange: (inspect: EsInspect | null) => void
  onContextMenu: (e: React.MouseEvent, connId: string, table?: string, database?: string) => void
  onRegisterTreeItem: (key: string, el: HTMLButtonElement | null) => void
}

/** Marks the matched part of a label; plain text elsewhere. */
const HighlightedText = ({ text, query }: { text: string; query: string }) => (
  <>
    {highlightParts(text, query).map((part, i) =>
      part.match ? (
        <mark key={i} className="rounded-sm bg-amber-200/70 text-foreground dark:bg-amber-500/40">
          {part.text}
        </mark>
      ) : (
        <span key={i}>{part.text}</span>
      )
    )}
  </>
)

/** The databases of one MongoDB connection, each opening into its collections. */
const MongoTreeRows = ({
  connId,
  databases,
  collections,
  openDbs,
  activeTable,
  onRetry,
  onToggleDb,
  onOpenCollection,
}: {
  connId: string
  databases: MongoLoad<string[]> | undefined
  collections: Record<string, MongoLoad<MongoCollectionEntry[]>>
  openDbs: Set<string>
  activeTable: DbTab | null
  onRetry: (connId: string) => void
  onToggleDb: (connId: string, database: string) => void
  onOpenCollection: (connId: string, database: string, collection: string) => void
}) => {
  if (!databases || databases.status === "loading") {
    return <p className="ml-2 text-xs text-muted-foreground">Loading.</p>
  }
  if (databases.status === "error") {
    return (
      <div className="ml-2 space-y-1 text-xs">
        <p role="alert" className="text-destructive">Databases failed to load: {databases.error}</p>
        <button type="button" className="rounded border px-1.5 py-0.5 hover:bg-accent" onClick={() => onRetry(connId)}>
          Retry
        </button>
      </div>
    )
  }
  const names = databases.value ?? []
  if (names.length === 0) return <p className="ml-2 text-xs text-muted-foreground">No databases.</p>
  return (
    <>
      {names.map((db) => {
        const key = mongoDbKey(connId, db)
        const open = openDbs.has(key)
        const cols = collections[key]
        return (
          <div key={db} className="space-y-0.5">
            <button
              type="button"
              aria-expanded={open}
              className="flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent"
              onClick={() => onToggleDb(connId, db)}
            >
              <span aria-hidden="true">{open ? "▾" : "▸"}</span>
              <span className="min-w-0 flex-1 truncate">{db}</span>
            </button>
            {open ? (
              <div className="ml-3 space-y-0.5">
                {!cols || cols.status === "loading" ? (
                  <p className="ml-2 text-xs text-muted-foreground">Loading.</p>
                ) : cols.status === "error" ? (
                  <p role="alert" className="ml-2 text-xs text-destructive">Collections failed to load: {cols.error}</p>
                ) : (cols.value ?? []).length === 0 ? (
                  <p className="ml-2 text-xs text-muted-foreground">No collections.</p>
                ) : (
                  (cols.value ?? []).map((col) => {
                    const isActive =
                      isMongoCollectionTab(activeTable) &&
                      activeTable?.connId === connId &&
                      activeTable?.database === db &&
                      activeTable?.table === col.name
                    return (
                      <button
                        key={col.name}
                        type="button"
                        className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""}`}
                        onClick={() => onOpenCollection(connId, db, col.name)}
                        title={col.type === "view" ? "View: read through the server, no own documents" : col.name}
                      >
                        <span aria-hidden="true">{col.type === "view" ? "◐" : "▤"}</span>
                        <span className="min-w-0 flex-1 truncate">{col.name}</span>
                        {col.type !== "collection" ? (
                          <span className="shrink-0 text-[10px] text-muted-foreground">{col.type}</span>
                        ) : null}
                      </button>
                    )
                  })
                )}
              </div>
            ) : null}
          </div>
        )
      })}
    </>
  )
}

export const ConnectionTree = ({
  conns,
  expandedConns,
  expandedDbs,
  connSchemas,
  dbSchemas,
  redisDbs,
  esIndices,
  esSystemVisible,
  esDocCounts,
  onLoadEsCounts,
  isEsGrouped,
  onToggleEsGroupByDate,
  activeTable,
  connSort,
  connOrder,
  connGroup,
  onConnGroupChange,
  loading,
  isFading,
  retryLabel,
  onSortChange,
  onOrderChange,
  onToggleConn,
  onToggleRedisConn,
  onToggleEsConn,
  onToggleEsSystem,
  onToggleDb,
  onSelectTreeTable,
  onOpenRedisDb,
  onOpenEsIndex,
  rmqTree,
  onToggleRabbitMqConn,
  onOpenRabbitMqVhost,
  mongoDbs,
  mongoCollections,
  mongoOpenDbs,
  onToggleMongoConn,
  onRetryMongoConn,
  onToggleMongoDb,
  onOpenMongoCollection,
  onEsInspectChange,
  onContextMenu,
  onRegisterTreeItem,
}: ConnectionTreeProps) => {
  const isActiveRedis = isRedisTab(activeTable)
  const isActiveEsIndex = isElasticsearchIndexTab(activeTable)
  const isActiveRmqVhost = isRabbitMqVhostTab(activeTable)
  // Sections over the list the server already sorted: a group never
  // reorders rows, it only wraps them into folders. A folder folds, and a
  // folder path such as "work/aws" nests.
  const groups = groupConnections(conns, connGroup)
  const [closedGroups, setClosedGroups] = useState<Set<string>>(new Set())
  // The date families the reader expanded, keyed by connection and group key.
  const [openEsGroups, setOpenEsGroups] = useState<Set<string>>(new Set())
  const [esQuery, setEsQuery] = useState("")
  // The search only exists in the grouped view, so the flat list never filters.
  // The search filters only the grouped view of each connection; the flat list never filters.
  const esConnById = new Map(conns.map((conn) => [conn.id, conn] as const))
  const esGroupedOf = (connId: string) => {
    const conn = esConnById.get(connId)
    return conn ? isEsGrouped(conn) : false
  }
  const esQueryOf = (connId: string) => (esGroupedOf(connId) ? esQuery : "")

  const toggleGroup = (key: string) => {
    setClosedGroups((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }

  const toggleEsGroup = (key: string) => {
    setOpenEsGroups((prev) => {
      const next = new Set(prev)
      if (next.has(key)) next.delete(key)
      else next.add(key)
      return next
    })
  }

  const entries = flattenGroups(groups, (key) => closedGroups.has(key))

  /** A hand-written data view: a click opens its pattern as one target, and nothing is written from it. */
  const renderDataView = (connId: string, view: ElasticsearchDataView) => {
    const isActive = isActiveEsIndex && activeTable?.connId === connId && activeTable?.index === view.pattern
    return (
      <button
        key={"v:" + view.pattern}
        type="button"
        className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""}`}
        onClick={() => onOpenEsIndex(connId, view.pattern)}
        title={"Open the data view: " + view.pattern}
      >
        <span>◫</span>
        <span className="min-w-0 flex-1 truncate">
          <HighlightedText text={view.name} query={esQueryOf(connId)} />
        </span>
        <span className="shrink-0 truncate text-muted-foreground">{view.pattern}</span>
      </button>
    )
  }

  /** One index row. Ctrl/Cmd+Click or right-click opens the split view; a click opens a tab. */
  const renderEsIndex = (connId: string, name: string, docsCount: number | null, indented: boolean) => {
    const isActive = isActiveEsIndex && activeTable?.connId === connId && activeTable?.index === name
    return (
      <button
        key={`i:${name}`}
        type="button"
        className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""} ${indented ? "pl-4" : ""}`}
        onClick={(e) => {
          if (e.ctrlKey || e.metaKey) {
            onEsInspectChange({ connId, index: name })
          } else {
            onOpenEsIndex(connId, name)
          }
        }}
        onContextMenu={(e) => {
          e.preventDefault()
          onEsInspectChange({ connId, index: name })
        }}
        title="Click to open in tab • Ctrl/Cmd+Click or Right-click for split view"
      >
        <span>🗃</span>
        <span className="min-w-0 flex-1 truncate">
          <HighlightedText text={esIndexLabel(name)} query={esQueryOf(connId)} />
        </span>
        <span className="shrink-0 tabular-nums text-muted-foreground">{esIndexDocs(docsCount)}</span>
      </button>
    )
  }

  /** A date family: its name opens its members as one target; the chevron only expands it. */
  const renderEsEntry = (connId: string, entry: EsIndexEntry) => {
    if (entry.kind === "index") return renderEsIndex(connId, entry.index.name, entry.index.docsCount, false)
    const groupId = `${connId}:${entry.key}`
    const open = openEsGroups.has(groupId)
    const target = esFamilyTarget(entry.indices)
    const isActive = isActiveEsIndex && activeTable?.connId === connId && activeTable?.index === target
    // Only the members whose count is still unknown are asked for.
    const countUnknown = () => {
      const names = entry.indices.filter((index) => index.docsCount === null).map((index) => index.name)
      if (names.length > 0) onLoadEsCounts(connId, names)
    }
    return (
      <div key={`g:${groupId}`} className="space-y-0.5">
        <div className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""}`}>
          <button
            type="button"
            aria-expanded={open}
            aria-label={open ? `Collapse ${entry.label}` : `Expand ${entry.label}`}
            onClick={() => {
              if (!open) countUnknown()
              toggleEsGroup(groupId)
            }}
            className="shrink-0 px-0.5 text-xs"
          >
            {open ? "▾" : "▸"}
          </button>
          <button
            type="button"
            title={`Open the ${entry.indices.length} indices of this family as one target`}
            onClick={() => {
              countUnknown()
              onOpenEsIndex(connId, target)
            }}
            className="flex min-w-0 flex-1 items-center gap-1 text-left"
          >
            <span>🗃</span>
            <span className="min-w-0 flex-1 truncate">
              <HighlightedText text={entry.label} query={esQueryOf(connId)} />
            </span>
            <span className="shrink-0 tabular-nums text-muted-foreground">{entry.indices.length} indices</span>
            <span className="shrink-0 tabular-nums text-muted-foreground">{esIndexDocs(entry.docsCount)}</span>
          </button>
        </div>
        {open ? entry.indices.map((index) => renderEsIndex(connId, index.name, index.docsCount, true)) : null}
      </div>
    )
  }

  return (
    <Card className="flex h-full min-h-0 flex-col">
      <CardHeader className="shrink-0 space-y-2 rounded-t-xl bg-card pb-2">
        <div className="flex items-center justify-between gap-2">
          <CardTitle className="flex items-center gap-2">
            Connections
            {loading ? <Loader2 className="size-3.5 animate-spin text-muted-foreground" aria-label="Loading." /> : null}
          </CardTitle>
          <span className="text-xs text-muted-foreground">{conns.length}</span>
        </div>

        {/* The list is arranged by the server, so picking a key or a
            direction here only sets the pair the next fetch asks for. The
            control sits under the panel header and above the rows. The card
            fills the column and only its body scrolls, so the header stays
            put: a sticky header cannot work here because Card clips overflow.
            The group is the Docs filter-group shape, with a thin outline on
            every segment. */}
        <div
          role="group"
          aria-label="Sort connections"
          className="flex shrink-0 flex-wrap items-center gap-1 rounded-lg border bg-muted/40 p-1"
        >
          {CONN_SORT_KEYS.map((key) => (
            <button
              key={key}
              type="button"
              aria-pressed={connSort === key}
              title={CONN_SORT_COPY[key].title}
              onClick={() => onSortChange(key)}
              className={
                "cursor-pointer rounded-md border px-2.5 py-1 text-xs font-medium " +
                (connSort === key
                  ? "border-border/60 bg-background text-foreground shadow-sm"
                  : "border-border/40 bg-background/40 text-muted-foreground hover:bg-background hover:text-foreground")
              }
            >
              {CONN_SORT_COPY[key].label}
            </button>
          ))}
          <span aria-hidden className="mx-0.5 h-4 w-px bg-border" />
          <button
            type="button"
            aria-pressed={connOrder === "desc"}
            aria-label={connOrder === "asc" ? "Sort descending" : "Sort ascending"}
            title={connOrder === "asc" ? "Sort descending" : "Sort ascending"}
            onClick={() => onOrderChange(connOrder === "asc" ? "desc" : "asc")}
            className="cursor-pointer rounded-md border border-border/40 bg-background/40 px-2 py-1 text-muted-foreground hover:bg-background hover:text-foreground"
          >
            {connOrder === "asc" ? <ArrowUp className="h-3.5 w-3.5" /> : <ArrowDown className="h-3.5 w-3.5" />}
          </button>
        </div>

        <div
          role="group"
          aria-label="Group connections"
          className="flex shrink-0 flex-wrap items-center gap-1 rounded-lg border bg-muted/40 p-1"
        >
          {CONN_GROUP_MODES.map((mode) => (
            <button
              key={mode}
              type="button"
              aria-pressed={connGroup === mode}
              title={CONN_GROUP_COPY[mode].title}
              onClick={() => onConnGroupChange(mode)}
              className={
                "cursor-pointer rounded-md border px-2 py-1 text-xs font-medium " +
                (connGroup === mode
                  ? "border-border/60 bg-background text-foreground shadow-sm"
                  : "border-border/40 bg-background/40 text-muted-foreground hover:bg-background hover:text-foreground")
              }
            >
              {CONN_GROUP_COPY[mode].label}
            </button>
          ))}
        </div>
      </CardHeader>

      <CardContent
        className={`min-h-0 flex-1 space-y-1 overflow-y-auto p-2 transition-opacity duration-150 ease-out ${isFading ? "opacity-0" : "opacity-100"}`}
      >
        {/* Tree rows stay plain <button>s on purpose: shadcn's Button bakes in
            a minimum height and text-sm, and these rows are one line at 20px
            (db rows) and 28px (connection rows) so a deep tree stays readable.
            The sort control above is the one exception: it is one segmented
            group, the same shape as the filter groups on the Docs list. */}
        {entries.map((entry) => {
          if (entry.kind === "group") {
            return (
              <button
                key={`g:${entry.node.key}`}
                type="button"
                aria-expanded={entry.open}
                title={entry.node.key}
                onClick={() => toggleGroup(entry.node.key)}
                style={{ paddingLeft: entry.depth * 12 + 4 }}
                className="flex w-full items-center gap-1 rounded py-0.5 pr-1 text-left text-[11px] font-medium uppercase tracking-wide text-muted-foreground hover:bg-accent hover:text-foreground"
              >
                <span className="text-xs">{entry.open ? "▾" : "▸"}</span>
                <span className="truncate">{entry.node.label}</span>
                <span className="ml-auto shrink-0 tabular-nums">{entry.node.count}</span>
              </button>
            )
          }
          const c = entry.conn
          return (
          <div key={c.id} className="space-y-1" style={{ marginLeft: entry.depth * 12 }}>
            <button
              className="flex w-full items-center gap-1 rounded px-1 py-1 text-left text-sm hover:bg-accent"
            title={c.name}
              onClick={() =>
                c.provider === "RabbitMq"
                  ? onToggleRabbitMqConn(c.id)
                  : c.provider === "MongoDb"
                    ? onToggleMongoConn(c.id)
                  : c.provider === "Elasticsearch"
                  ? onToggleEsConn(c.id)
                  : c.provider === "Redis"
                    ? onToggleRedisConn(c.id)
                    : onToggleConn(c.id)
              }
              onContextMenu={(e) => {
                e.preventDefault()
                onContextMenu(e, c.id)
              }}
            >
              <span className="text-xs">{expandedConns.has(c.id) ? "▾" : "▸"}</span>
              <span className="truncate font-medium">{c.name}</span>
            </button>

            {expandedConns.has(c.id) ? (
              <div className="ml-3 space-y-0.5">
                {c.provider === "Elasticsearch" ? (
                  <>
                    {/* The system-index toggle: system indices are usually noise in
                        an everyday cluster, and the backend answers includeSystem for them. */}
                    <button
                      type="button"
                      className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${esSystemVisible.has(c.id) ? "text-foreground" : "text-muted-foreground"}`}
                      aria-pressed={esSystemVisible.has(c.id)}
                      title={esSystemVisible.has(c.id) ? "Hide system indices" : "Show system indices"}
                      onClick={() => onToggleEsSystem(c.id)}
                    >
                      <span aria-hidden="true">{esSystemVisible.has(c.id) ? "☑" : "☐"}</span>
                      <span className="truncate">system indices</span>
                    </button>
                    {/* The date toggle is global: one choice for every Elasticsearch connection. */}
                    <button
                      type="button"
                      className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isEsGrouped(c) ? "text-foreground" : "text-muted-foreground"}`}
                      aria-pressed={isEsGrouped(c)}
                      title={isEsGrouped(c) ? "Show every index as its own row" : "Fold dated indices into one row per family"}
                      onClick={() => onToggleEsGroupByDate(c)}
                    >
                      <span aria-hidden="true">{isEsGrouped(c) ? "☑" : "☐"}</span>
                      <span className="truncate">group by date</span>
                    </button>
                    {isEsGrouped(c) && esIndices[c.id] ? (
                      <div className="relative">
                        <Input
                          type="search"
                          value={esQuery}
                          onChange={(event) => setEsQuery(event.target.value)}
                          placeholder="Search indices"
                          aria-label="Search indices"
                          className="h-7 pr-7 text-xs md:text-xs"
                        />
                        {esQuery ? (
                          <button
                            type="button"
                            aria-label="Clear search"
                            title="Clear search"
                            onClick={() => setEsQuery("")}
                            className="absolute inset-y-0 right-1 my-auto flex size-5 items-center justify-center rounded text-muted-foreground hover:bg-accent hover:text-foreground"
                          >
                            <span aria-hidden="true">×</span>
                          </button>
                        ) : null}
                      </div>
                    ) : null}
                    {/* Data views come first: each opens its pattern as one target, above the automatic groups. */}
                    {filterDataViews(c.dataViews ?? [], esQueryOf(c.id)).map((view) => renderDataView(c.id, view))}
                    {esIndices[c.id] ? (
                      isEsGrouped(c) ? (
                        groupIndicesByDate(
                          filterIndicesByQuery(
                            applyDocCounts(visibleIndices(esIndices[c.id] ?? [], esSystemVisible.has(c.id)), esDocCounts[c.id] ?? {}),
                            esQueryOf(c.id),
                          ),
                          c.showIndicesAsDataViews === true,
                        ).map((entry) => renderEsEntry(c.id, entry))
                      ) : (
                        applyDocCounts(visibleIndices(esIndices[c.id] ?? [], esSystemVisible.has(c.id)), esDocCounts[c.id] ?? {}).map((index) =>
                          renderEsIndex(c.id, index.name, index.docsCount, false)
                        )
                      )
                    ) : (
                      <p className="ml-2 text-xs text-muted-foreground">Loading.</p>
                    )}
                  </>
                ) : c.provider === "RabbitMq" ? (
                  rmqTree[c.id] ? (
                    rmqTree[c.id].vhosts.length === 0 ? (
                      <p className="ml-2 text-xs text-muted-foreground">No vhosts.</p>
                    ) : (
                      rmqTree[c.id].vhosts.map((vh) => {
                        const isActive = isActiveRmqVhost && activeTable?.connId === c.id && activeTable?.rmqVhost === vh.name
                        return (
                          <button
                            key={vh.name}
                            type="button"
                            className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""}`}
                            onClick={() => onOpenRabbitMqVhost(c.id, vh.name)}
                            title="Open vhost: its queues and exchanges"
                          >
                            <span>▦</span>
                            <span className="min-w-0 flex-1 truncate">vhost {vh.name}</span>
                          </button>
                        )
                      })
                    )
                  ) : (
                    <p className="ml-2 text-xs text-muted-foreground">Loading.</p>
                  )
                ) : c.provider === "MongoDb" ? (
                  <MongoTreeRows
                    connId={c.id}
                    databases={mongoDbs[c.id]}
                    collections={mongoCollections}
                    openDbs={mongoOpenDbs}
                    activeTable={activeTable}
                    onRetry={onRetryMongoConn}
                    onToggleDb={onToggleMongoDb}
                    onOpenCollection={onOpenMongoCollection}
                  />
                ) : c.provider === "Redis" ? (
                  redisDbs[c.id] ? (
                    visibleRedisDbs(
                      redisDbs[c.id],
                      isActiveRedis && activeTable?.connId === c.id ? (activeTable?.redisDb ?? 0) : null,
                    ).map((db) => {
                      const isActive =
                        isActiveRedis && activeTable?.connId === c.id && activeTable?.redisDb === db.index
                      return (
                        <button
                          key={db.index}
                          className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${isActive ? "bg-accent font-medium" : ""}`}
                          onClick={() => onOpenRedisDb(c.id, db.index)}
                        >
                          <span>🗄</span>
                          <span className="min-w-0 flex-1 truncate">{dbRowLabel(db)}</span>
                          <span className="shrink-0 tabular-nums text-muted-foreground">{dbRowCount(db)}</span>
                          {dbRowAsOf(db) ? (
                            <span className="shrink-0 text-[10px] text-amber-700 dark:text-amber-400">{dbRowAsOf(db)}</span>
                          ) : null}
                        </button>
                      )
                    })
                  ) : (
                    <p className="ml-2 text-xs text-muted-foreground">Loading.</p>
                  )
                ) : !connSchemas[c.id] || retryLabel(c.id) ? (
                  <p className="ml-2 flex items-center gap-1.5 text-xs text-muted-foreground">
                    <Loader2 className="size-3 animate-spin" />
                    {retryLabel(c.id) ?? "Loading…"}
                  </p>
                ) : null}

                {c.provider !== "Redis" && c.isServerLevel ? (
                  /* A server-level connection reaches every database on the
                     server, so the tree lists them before the tables. */
                  (connSchemas[c.id]?.databases ?? []).map((db) => {
                    const key = `${c.id}:${db}`
                    return (
                      <div key={key} className="space-y-0.5">
                        <button
                          className="flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent"
                          onClick={() => onToggleDb(c.id, db)}
                        >
                          <span className="text-xs">{expandedDbs.has(key) ? "▾" : "▸"}</span>
                          <span className="truncate font-medium">{db}</span>
                        </button>
                        {expandedDbs.has(key) ? (
                          <div className="ml-3 space-y-0.5">
                            {(dbSchemas[key]?.tables ?? []).map((t) => (
                              <button
                                key={`${key}:${t.name}`}
                                ref={(el) => onRegisterTreeItem(`${key}:${t.name}`, el)}
                                className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${activeTable?.connId === c.id && activeTable?.table === t.name && activeTable?.database === db ? "bg-accent font-medium" : ""}`}
                                onClick={() => onSelectTreeTable(c.id, t.name, db)}
                                onContextMenu={(e) => {
                                  e.preventDefault()
                                  onContextMenu(e, c.id, t.name, db)
                                }}
                              >
                                <span>📄</span>
                                <span className="truncate">{t.name}</span>
                              </button>
                            ))}
                            {!dbSchemas[key] || retryLabel(key) ? (
                              <p className="ml-2 flex items-center gap-1.5 text-xs text-muted-foreground">
                                <Loader2 className="size-3 animate-spin" />
                                {retryLabel(key) ?? "Loading…"}
                              </p>
                            ) : null}
                          </div>
                        ) : null}
                      </div>
                    )
                  })
                ) : (
                  (connSchemas[c.id]?.tables ?? []).map((t) => (
                    <button
                      key={t.name}
                      ref={(el) => onRegisterTreeItem(`${c.id}:${t.name}`, el)}
                      className={`flex w-full items-center gap-1 rounded px-1 py-0.5 text-left text-xs hover:bg-accent ${activeTable?.connId === c.id && activeTable?.table === t.name ? "bg-accent font-medium" : ""}`}
                      onClick={() => onSelectTreeTable(c.id, t.name)}
                      onContextMenu={(e) => {
                        e.preventDefault()
                        onContextMenu(e, c.id, t.name)
                      }}
                    >
                      <span>📄</span>
                      <span className="truncate">{t.name}</span>
                    </button>
                  ))
                )}
              </div>
            ) : null}
          </div>
          )
        })}
        {conns.length === 0 && !loading ? <p className="text-sm text-muted-foreground">No connections.</p> : null}
      </CardContent>
    </Card>
  )
}

