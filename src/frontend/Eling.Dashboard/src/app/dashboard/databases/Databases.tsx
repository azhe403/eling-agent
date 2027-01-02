"use client"

import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import { RefreshCw, Plus } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"
import { Button } from "@/components/ui/button"

import { DbTab, isRedisTab, isElasticsearchIndexTab, isSqlQueryTab, isRabbitMqVhostTab, isMongoCollectionTab, tabKey, persistableTab, sanitizePersistedTab } from "./db-tabs"
import { fetchMongoDatabases, fetchMongoCollections, mongoDbKey, type MongoLoad } from "./mongo-client"
import { fetchRabbitMqVhosts, fetchRabbitMqQueues, fetchRabbitMqExchanges } from "./rabbitmq-client"
import { fetchEsDocCounts, fetchEsIndices } from "./es-client"

/** How many explicit index names one counts request carries. */
const ES_COUNT_BATCH = 100
import { serializeBrowseParam, parseBrowseParam } from "./filter-model"
import { effectiveBrowseLimit, effectiveBrowsePage } from "./utils/browse-paging"
import { ddlFromQueryResult, ddlFromSchema, ddlSqlFor } from "./utils/ddl"
import { DEFAULT_CONN_GROUP, parseConnGroup, type ConnGroupMode } from "./utils/conn-grouping"
import { parseTreeWidth, resolveTreeWidth } from "./utils/tree-width"
import { toggleSortColumn, type BrowseFilter, type BrowseSort } from "./filter-model"
import { RedisDbInfo, fetchRedisDatabases, pickRedisDb, parseRedisDb } from "./redis-browser"
import {
  DEFAULT_CONN_ORDER,
  DEFAULT_CONN_SORT,
  connSortQuery,
  resolveConnSort,
  type ConnSortKey,
  type ConnSortOrder,
} from "./conn-sorting"
import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { useMemoriesSse } from "@/hooks/use-memories-sse"
import { useMediaQuery } from "@/hooks/use-media-query"
import { WORKSPACE_PANEL_BREAKPOINT, XL_BREAKPOINT } from "@/lib/constants"

import type { DbConn, Detected, Provider, QueryResult, ElasticsearchIndexInfo, EsInspect, RabbitMqExchange, RabbitMqQueue, RabbitMqTree, MongoCollectionEntry } from "./types"
import type { RmqVhostView } from "./rabbitmq-view"
import type { SqlFileRow } from "./sql-workspace/useSqlFiles"
import { API } from "./utils"
import { apiFetch } from "@/lib/api"

import { useNotifications } from "./hooks/useNotifications"
import { useConnectionForm } from "./hooks/useConnectionForm"
import { useSchema } from "./hooks/useSchema"
import { useRedisBrowser } from "./hooks/useRedisBrowser"
import { useTableData, useTableMutations } from "./hooks/useTableData"
import { useExplorerTabs } from "./hooks/useExplorerTabs"

import { DetectedConnectionsCard } from "./components/DetectedConnectionsCard"
import { ExplorerPanels } from "./components/ExplorerPanels"
import { ConnectionForm } from "./components/connection-form/ConnectionForm"
import { DeleteConnectionDialog } from "./components/dialogs/DeleteConnectionDialog"
import { ImportConfirmDialog } from "./components/dialogs/ImportConfirmDialog"
import { DeleteRowConfirmDialog } from "./components/dialogs/DeleteRowConfirmDialog"
import { ReadOnlyDeleteDialog } from "./components/dialogs/ReadOnlyDeleteDialog"
import { HostPathPicker } from "@/components/host-path-picker"
import { NotificationStack } from "./components/notifications/NotificationToast"
import { TreeContextMenu, type TreeContextMenuState } from "./components/context-menus/TreeContextMenu"
import { TabContextMenu, type TabContextMenuState } from "./components/context-menus/TabContextMenu"
import { CellContextMenu, type CellContextMenuState } from "./components/context-menus/CellContextMenu"

/** The grouping the first paint should use: the URL, then the remembered mode, then flat. */
function initialConnGroup(): ConnGroupMode {
  if (typeof window === "undefined") return DEFAULT_CONN_GROUP
  try {
    const params = new URLSearchParams(window.location.search)
    const raw = localStorage.getItem("db.explorer.state")
    const st = raw ? JSON.parse(raw) : null
    return parseConnGroup(params.get("group") ?? st?.group)
  } catch {
    return DEFAULT_CONN_GROUP
  }
}

/** Whether Elasticsearch indices fold into date families: remembered in the explorer state, off by default. */
function initialEsGroupByDate(): boolean {
  if (typeof window === "undefined") return false
  try {
    const raw = localStorage.getItem("db.explorer.state")
    return raw ? JSON.parse(raw)?.esGroupByDate === true : false
  } catch {
    return false
  }
}

/** The pair the first fetch should ask for: the URL, then the remembered pair, then the default. */
function initialConnSort(): { sort: ConnSortKey; order: ConnSortOrder } {
  if (typeof window === "undefined") {
    return { sort: DEFAULT_CONN_SORT, order: DEFAULT_CONN_ORDER }
  }
  try {
    const params = new URLSearchParams(window.location.search)
    const raw = localStorage.getItem("db.explorer.state")
    const st = raw ? JSON.parse(raw) : null
    return resolveConnSort({
      urlSort: params.get("sort"),
      urlOrder: params.get("order"),
      savedSort: st?.sort,
      savedOrder: st?.order,
    })
  } catch {
    return { sort: DEFAULT_CONN_SORT, order: DEFAULT_CONN_ORDER }
  }
}

export function Databases() {
  const { notifications, notify: notifyDb, dismiss: dismissNotification } = useNotifications()

  // Connections
  const [conns, setConns] = useState<DbConn[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [detected, setDetected] = useState<Detected[]>([])
  const [selectedKeys, setSelectedKeys] = useState<string[]>([])
  const [deletingConn, setDeletingConn] = useState<DbConn | null>(null)

  // The order the connections list is drawn in. The pair lives in the URL
  // (a shared link or the back button is a deliberate choice) and in
  // localStorage (the choice the reader made last time). It is resolved in a
  // lazy initializer rather than the restore effect: the restore effect runs
  // after the first load(), so resolving there would fetch the default order
  // and then visibly reorder the list on every reload.
  const [connSort, setConnSort] = useState<ConnSortKey>(() => initialConnSort().sort)
  const [connOrder, setConnOrder] = useState<ConnSortOrder>(() => initialConnSort().order)
  // How those rows are sectioned. Same persistence chain as the sort pair,
  // and it changes nothing about the order the server sent.
  const [connGroup, setConnGroup] = useState<ConnGroupMode>(() => initialConnGroup())

  // The Connections column's dragged width, remembered in the same explorer
  // state as the sort pair; null follows the screen's default.
  const [treeWidth, setTreeWidth] = useState<number | null>(() => {
    if (typeof window === "undefined") return null
    try {
      const raw = localStorage.getItem("db.explorer.state")
      return parseTreeWidth(raw ? JSON.parse(raw)?.treeWidth : null)
    } catch {
      return null
    }
  })

  // Every folder already in use, for the picker in the connection form:
  // choosing from it is what keeps a group name from being mistyped.
  const groupOptions = useMemo(
    () =>
      Array.from(new Set(conns.map((c) => c.group?.trim()).filter((g): g is string => !!g))).sort((a, b) =>
        a.localeCompare(b)
      ),
    [conns]
  )

  // The list fades out, the new order is painted into it, and it fades back
  // in. Everything else (an error, a refresh, the initial load) goes through
  // the same path, so "sort" and "reload" never look different. Two phases are
  // needed because the DOM cannot both show the old rows fading out and the
  // new rows at the same instant.
  const [isListFading, setIsListFading] = useState(false)
  const fadeOutMs = 150

  // The tree
  const [expandedConns, setExpandedConns] = useState<Set<string>>(new Set())
  const [expandedDbs, setExpandedDbs] = useState<Set<string>>(new Set())
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [schemaConnId, setSchemaConnId] = useState<string | null>(null)
  const [treeCtxMenu, setTreeCtxMenu] = useState<TreeContextMenuState | null>(null)
  const treeItemRefs = useRef<Record<string, HTMLButtonElement | null>>({})
  const asideRef = useRef<HTMLElement | null>(null)
  const autoScrollPendingRef = useRef(false)

  // The tab that is on screen. The ref mirrors it, so a request that is
  // already on its way can tell which table it was asked for.
  const [activeTable, setActiveTable] = useState<DbTab | null>(null)
  const [openTabs, setOpenTabs] = useState<DbTab[]>([])
  const [rightTab, setRightTab] = useState<"data" | "schema" | "sql" | "ddl">("data")
  const [ddlText, setDdlText] = useState("")
  const [ddlLoading, setDdlLoading] = useState(false)
  const [ddlError, setDdlError] = useState<string | null>(null)
  const [ddlNonce, setDdlNonce] = useState(0)
  const ddlSeqRef = useRef(0)
  const [tabCtxMenu, setTabCtxMenu] = useState<TabContextMenuState | null>(null)
  const rightTabRef = useRef(rightTab)
  const activeTableRef = useRef<DbTab | null>(null)
  const activeTabElRef = useRef<HTMLDivElement | null>(null)
  useEffect(() => { rightTabRef.current = rightTab }, [rightTab])
  useEffect(() => { activeTableRef.current = activeTable }, [activeTable])

  // The grid
  const [cellCtxMenu, setCellCtxMenu] = useState<CellContextMenuState | null>(null)

  // Schemas
  //
  // A Redis connection is not a table store: /schema refuses it, so the schema
  // hook is told which connections it may ask about. An Elasticsearch
  // connection is refused too - its routes answer SQL-only operations with a
  // refusal (see ElasticsearchRequirement.NotSql). A connection that is not
  // in the list yet is still allowed through - `conns` loads asynchronously,
  // and refusing an unknown id would skip the one read that matters when the
  // list is empty on first paint.
  const connsRef = useRef<DbConn[]>([])
  useEffect(() => { connsRef.current = conns }, [conns])
  const isSqlConnection = useCallback((connId: string) => {
    const conn = connsRef.current.find((c) => c.id === connId)
    return conn ? conn.provider !== "Redis" && conn.provider !== "Elasticsearch" && conn.provider !== "RabbitMq" && conn.provider !== "MongoDb" : true
  }, [])

  // A 404 from /schema can only mean the connection is gone from the registry
  // (deleted in another tab or by the agent, or this page is pointed at another
  // backend). The key it reports is the retry ladder's cache key: the
  // connection id, or `id:database` for one database on a server-level
  // connection. Either way the connection is gone, so its expanded rows go
  // with it - otherwise the tree keeps probing a dead id forever. The list
  // re-reads itself, throttled: one dead row in a tree full of them must not
  // fan out into a reload per row.
  const reloadListRef = useRef<() => void>(() => {})
  const lastMissingReloadAt = useRef(0)
  const handleConnectionMissing = useCallback((key: string) => {
    const connId = key.includes(":") ? key.slice(0, key.indexOf(":")) : key
    setExpandedConns((prev) => {
      if (!prev.has(connId)) return prev
      const next = new Set(prev)
      next.delete(connId)
      return next
    })
    setExpandedDbs((prev) => {
      const prefix = `${connId}:`
      let changed = false
      const next = new Set<string>()
      for (const candidate of prev) {
        if (candidate === key || candidate.startsWith(prefix)) { changed = true; continue }
        next.add(candidate)
      }
      return changed ? next : prev
    })
    const now = Date.now()
    if (now - lastMissingReloadAt.current < 2000) return
    lastMissingReloadAt.current = now
    reloadListRef.current()
  }, [])

  const {
    schemaInfo,
    setSchemaInfo,
    connSchemas,
    setConnSchemas,
    dbSchemas,
    setDbSchemas,
    schemaLoading,
    connSchemasRef,
    dbSchemasRef,
    schemaConnIdRef,
    ensureSchema,
    ensureDbSchema,
    loadSchema,
    retryLabel,
    KEEP_FRESH_MS,
  } = useSchema(notifyDb, isSqlConnection, handleConnectionMissing)

  // Redis
  const {
    redisDbs,
    setRedisDbs,
    redisPages,
    redisExpanded,
    redisInspectKey,
    setRedisInspectKey,
    redisLoading,
    redisInspect,
    setRedisInspect,
    redisInspectOpen,
    setRedisInspectOpen,
    redisPrefix,
    setRedisPrefix,
    redisRootPrefix,
    redisDeleteTarget,
    setRedisDeleteTarget,
    redisDeleteOpen,
    setRedisDeleteOpen,
    redisPrefixPreviewTarget,
    redisPrefixPreviewOpen,
    setRedisPrefixPreviewOpen,
    redisPreview,
    redisPreviewLoading,
    redisMutating,
    redisAutoRefresh,
    setRedisAutoRefresh,
    redisAutoRefreshMs,
    setRedisAutoRefreshMs,
    loadRedisDatabases,
    fetchRedisPrefix,
    loadMoreRedis,
    browseRedisPrefix,
    rootRedisPrefix,
    collapseRedis,
    toggleRedisPrefix,
    selectRedisKey,
    toggleRedisConn,
    openRedisDb,
    deleteRedisKey,
    previewRedisPrefix,
    deleteRedisPrefix,
  } = useRedisBrowser({
    notifyDb,
    activeTable,
    setActiveTable,
    activeTableRef,
    setSelectedId,
    setSchemaConnId,
    setOpenTabs,
    setRightTab,
    expandedConns,
    setExpandedConns,
    conns,
  })

  const activeRedisDb = isRedisTab(activeTable ?? null) ? (activeTable?.redisDb ?? 0) : 0

  // Elasticsearch
  const [esIndices, setEsIndices] = useState<Record<string, ElasticsearchIndexInfo[]>>({})
  // The counts an opened date family read, per connection. A list refresh drops them.
  const [esDocCounts, setEsDocCounts] = useState<Record<string, Record<string, number>>>({})
  /** Connections with the ".system indices" toggle on: the tree shows their system indices. */
  const [esSystemVisible, setEsSystemVisible] = useState<Set<string>>(new Set())
  // The date-family grouping is one choice for every Elasticsearch connection.
  const [esGroupByDate, setEsGroupByDate] = useState<boolean>(() => initialEsGroupByDate())
  // A connection with the data-view setting opens grouped and its toggle lasts for the session; other connections keep the remembered choice.
  const [esGroupOverride, setEsGroupOverride] = useState<Record<string, boolean>>({})
  const isEsGrouped = useCallback(
    (conn: DbConn) => (conn.showIndicesAsDataViews ? (esGroupOverride[conn.id] ?? true) : esGroupByDate),
    [esGroupByDate, esGroupOverride]
  )
  const toggleEsGroupByDate = useCallback(
    (conn: DbConn) => {
      if (conn.showIndicesAsDataViews) {
        setEsGroupOverride((prev) => ({ ...prev, [conn.id]: !(prev[conn.id] ?? true) }))
      } else {
        setEsGroupByDate((on) => !on)
      }
    },
    []
  )

  const loadEsIndices = useCallback(
    async (connId: string, includeSystem = false) => {
      try {
        const list = await fetchEsIndices(connId, includeSystem)
        setEsIndices((prev) => ({ ...prev, [connId]: list }))
        setEsDocCounts((prev) => ({ ...prev, [connId]: {} }))
      } catch (e: unknown) {
        notifyDb("error", "Elasticsearch indices failed", e instanceof Error ? e.message : String(e))
      }
    },
    [notifyDb]
  )

  /** Counts the named indices of one opened family; a failed batch is logged and leaves its rows without numbers. */
  const loadEsCounts = useCallback(async (connId: string, names: string[]) => {
    for (let i = 0; i < names.length; i += ES_COUNT_BATCH) {
      try {
        const counts = await fetchEsDocCounts(connId, names.slice(i, i + ES_COUNT_BATCH))
        setEsDocCounts((prev) => ({ ...prev, [connId]: { ...(prev[connId] ?? {}), ...counts } }))
      } catch (e: unknown) {
        console.warn("Elasticsearch document counts failed", connId, e)
      }
    }
  }, [])

  /** Turns the ".system indices" toggle of one connection on or off. */
  const toggleEsSystem = useCallback(
    (connId: string) => {
      const show = !esSystemVisible.has(connId)
      setEsSystemVisible((prev) => {
        const next = new Set(prev)
        if (show) next.add(connId)
        else next.delete(connId)
        return next
      })
      void loadEsIndices(connId, show)
    },
    [esSystemVisible, loadEsIndices]
  )

  /** Elasticsearch split-view inspect state (like Redis). */
  const [esInspect, setEsInspect] = useState<EsInspect | null>(null)

  // RabbitMQ: one browse tree per connection, loaded when the connection opens.
  const [rmqTree, setRmqTree] = useState<Record<string, RabbitMqTree>>({})

  // Each vhost tab keeps its sub-tab, search, open groups, paging and pick, so
  // switching to another tab and back shows what was open.
  const [rmqViews, setRmqViews] = useState<Record<string, RmqVhostView>>({})
  const setRmqView = useCallback((key: string, view: RmqVhostView) => {
    setRmqViews((prev) => ({ ...prev, [key]: view }))
  }, [])
  // A closed vhost tab forgets its view, so reopening it starts fresh.
  useEffect(() => {
    const open = new Set(openTabs.filter((t) => isRabbitMqVhostTab(t)).map((t) => tabKey(t)))
    // eslint-disable-next-line react-hooks/set-state-in-effect -- dropping the views of closed tabs is the effect's job.
    setRmqViews((prev) => {
      const stale = Object.keys(prev).filter((key) => !open.has(key))
      if (stale.length === 0) return prev
      const next = { ...prev }
      for (const key of stale) delete next[key]
      return next
    })
  }, [openTabs])

  const loadRabbitMq = useCallback(
    async (connId: string) => {
      try {
        const vhosts = await fetchRabbitMqVhosts(connId)
        const queues: Record<string, RabbitMqQueue[]> = {}
        const exchanges: Record<string, RabbitMqExchange[]> = {}
        await Promise.all(
          vhosts.map(async (v) => {
            const [qs, xs] = await Promise.all([
              fetchRabbitMqQueues(connId, v.name),
              fetchRabbitMqExchanges(connId, v.name),
            ])
            queues[v.name] = qs
            exchanges[v.name] = xs
          })
        )
        setRmqTree((prev) => ({ ...prev, [connId]: { vhosts, queues, exchanges } }))
      } catch (e: unknown) {
        notifyDb("error", "RabbitMQ browse failed", e instanceof Error ? e.message : String(e))
      }
    },
    [notifyDb]
  )

  const toggleRabbitMqConn = useCallback((id: string) => {
    setExpandedConns((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }, [])

  /** Opens one RabbitMQ vhost, with its queues and exchanges, in a tab of its own. */
  const openRabbitMqVhost = useCallback((connId: string, vhost: string) => {
    const tab: DbTab = { connId, table: vhost, kind: "rabbitmq-vhost", rmqVhost: vhost }
    setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(tab)) ? prev : [...prev, tab]))
    setActiveTable(tab)
    activeTableRef.current = tab
    setSelectedId(connId)
    setRightTab("data")
  }, [])

  // MongoDB: each connection's databases, and each opened database's collections. A failed
  // load is kept as its error; only the user's click or Refresh reads again, never a loop.
  const [mongoDbs, setMongoDbs] = useState<Record<string, MongoLoad<string[]>>>({})
  const [mongoCollections, setMongoCollections] = useState<Record<string, MongoLoad<MongoCollectionEntry[]>>>({})
  const [mongoOpenDbs, setMongoOpenDbs] = useState<Set<string>>(new Set())

  const loadMongoDatabases = useCallback(
    async (connId: string) => {
      setMongoDbs((prev) => ({ ...prev, [connId]: { status: "loading" } }))
      try {
        const names = await fetchMongoDatabases(connId)
        setMongoDbs((prev) => ({ ...prev, [connId]: { status: "ready", value: names } }))
      } catch (e: unknown) {
        const message = e instanceof Error ? e.message : String(e)
        setMongoDbs((prev) => ({ ...prev, [connId]: { status: "error", error: message } }))
        notifyDb("error", "MongoDB browse failed", message)
      }
    },
    [notifyDb]
  )

  const loadMongoCollections = useCallback(
    async (connId: string, database: string) => {
      const key = mongoDbKey(connId, database)
      setMongoCollections((prev) => ({ ...prev, [key]: { status: "loading" } }))
      try {
        const list = await fetchMongoCollections(connId, database)
        setMongoCollections((prev) => ({ ...prev, [key]: { status: "ready", value: list } }))
      } catch (e: unknown) {
        const message = e instanceof Error ? e.message : String(e)
        setMongoCollections((prev) => ({ ...prev, [key]: { status: "error", error: message } }))
        notifyDb("error", "MongoDB collections failed", message)
      }
    },
    [notifyDb]
  )

  const toggleMongoConn = useCallback((id: string) => {
    setExpandedConns((prev) => {
      const next = new Set(prev)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      return next
    })
  }, [])

  /** Opening a database reads its collections the first time, or again after a failed read. */
  const toggleMongoDb = useCallback(
    (connId: string, database: string) => {
      const key = mongoDbKey(connId, database)
      const opening = !mongoOpenDbs.has(key)
      setMongoOpenDbs((prev) => {
        const next = new Set(prev)
        if (next.has(key)) next.delete(key)
        else next.add(key)
        return next
      })
      const current = mongoCollections[key]
      if (opening && (!current || current.status === "error")) void loadMongoCollections(connId, database)
    },
    [mongoOpenDbs, mongoCollections, loadMongoCollections]
  )

  /** Opens one MongoDB collection in a tab of its own. */
  const openMongoCollection = useCallback(
    (connId: string, database: string, collection: string) => {
      const tab: DbTab = { connId, table: collection, database, kind: "mongo-collection" }
      setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(tab)) ? prev : [...prev, tab]))
      setActiveTable(tab)
      activeTableRef.current = tab
      setSelectedId(connId)
      setRightTab("data")
    },
    [setOpenTabs, setActiveTable, setSelectedId, setRightTab]
  )

  /** Opens one index of a connection in a tab of its own. */
  const openEsIndex = useCallback(
    (connId: string, index: string) => {
      const tab: DbTab = { connId, table: index, kind: "elasticsearch-index", index }
      setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(tab)) ? prev : [...prev, tab]))
      setActiveTable(tab)
      activeTableRef.current = tab
      setSelectedId(connId)
      setRightTab("data")
    },
    [setOpenTabs, setActiveTable, setSelectedId, setRightTab]
  )

  /** Opens an index in split-view (index tree on left, viewer on right). */
  const openEsIndexInSplitView = useCallback(
    (connId: string, index: string) => {
      setEsInspect({ connId, index })
      setRightTab("data")
    },
    [setRightTab]
  )

  /** Closes the ES split-view inspector. */
  const closeEsInspect = useCallback(() => {
    setEsInspect(null)
  }, [])

  // SQL
  const [sql, setSql] = useState("SELECT 1")
  const [sqlTableRequest, setSqlTableRequest] = useState<{ table: string; connId: string; database: string | null; nonce: number } | null>(null)
  const [qResult, setQResult] = useState<QueryResult | null>(null)
  const [qLoading, setQLoading] = useState(false)

  // Forms
  const {
    create,
    setCreate,
    createEffectiveName,
    createPortInvalid,
    createReady,
    createPayload,
    resetCreate,
    changeCreateProvider,
    edit,
    setEdit,
    editPortInvalid,
    editReady,
    editPayload,
    openEdit,
    closeEdit,
    createServerKey,
    editServerKey,
  } = useConnectionForm()
  const [showCreate, setShowCreate] = useState(false)
  const [createTestResult, setCreateTestResult] = useState<{ ok: boolean; message: string; latencyMs: number } | null>(null)
  const [createTesting, setCreateTesting] = useState(false)
  const [editTestResult, setEditTestResult] = useState<{ ok: boolean; message: string; latencyMs: number } | null>(null)
  const [editTesting, setEditTesting] = useState(false)

  // The path picker dialog (SQLite file selection)
  const [showPicker, setShowPicker] = useState(false)
  const [pickerTarget, setPickerTarget] = useState<"create" | "edit">("create")

  // Import
  const [showImportConfirm, setShowImportConfirm] = useState(false)

  const selectedConn = conns.find((c) => c.id === selectedId)
  const selectedIsReadOnly = selectedConn?.readOnly === true
  const selectedIsRedis = selectedConn?.provider === "Redis"

  const isWide = useMediaQuery(`(min-width: ${XL_BREAKPOINT}px)`)
  const isWideScreen = useMediaQuery(`(min-width: ${WORKSPACE_PANEL_BREAKPOINT}px)`)

  /* ---------------------------------------------------------------- the list */

  const load = useCallback(async () => {
    setLoading(true)
    const reducedMotion = typeof window !== "undefined" && window.matchMedia("(prefers-reduced-motion: reduce)").matches
    // Fade the visible connections out before the request starts, so the list
    // never re-flows under a reader mid-glance.
    if (!reducedMotion) setIsListFading(true)
    try {
      if (!reducedMotion) await new Promise((resolve) => setTimeout(resolve, fadeOutMs))

      const data = await apiFetch<DbConn[]>(API + connSortQuery(connSort, connOrder), { cache: "no-store" })
      setConns(data)
      // The list is ground truth: an expanded id that is not in it anymore
      // (connection deleted elsewhere) is pruned here, or the 30-second
      // freshness loop keeps firing requests at a corpse forever.
      const valid = new Set(data.map((c) => c.id))
      setExpandedConns((prev) => {
        const next = new Set([...prev].filter((id) => valid.has(id)))
        return next.size === prev.size ? prev : next
      })
      setExpandedDbs((prev) => {
        const next = new Set([...prev].filter((key) => valid.has(key.slice(0, key.indexOf(":")))))
        return next.size === prev.size ? prev : next
      })
    } catch (e: unknown) {
      notifyDb("error", e instanceof Error ? e.message : "failed")
    } finally {
      setLoading(false)
      setIsListFading(false)
    }
  }, [notifyDb, connSort, connOrder])

  useEffect(() => {
    const id = setTimeout(() => { void load() }, 0)
    return () => clearTimeout(id)
  }, [load])

  // A connection added outside this tab - the agent's db_import_connections,
  // a second browser tab, or another eling process - writes the shared registry
  // file, and the backend broadcasts "databases" for it. Reload so the new
  // connection appears without anybody pressing Refresh.
  const reloadOnRegistryChange = useCallback(() => { void load() }, [load])
  useMemoriesSse(reloadOnRegistryChange, undefined, ["databases"])
  // The schema hook 404s through the same door: gone from the registry means
  // the list is stale, so it asks for a fresh one.
  useEffect(() => { reloadListRef.current = reloadOnRegistryChange }, [reloadOnRegistryChange])

  /* ------------------------------------------------------------ the schemas */

  // Keep what is on screen current: a tree left open a while should not go
  // stale. The read is cache-first, so it paints from the snapshot and asks
  // again - it never blocks the screen. The next tick is half a minute away,
  // so a slow database cannot stack two of them.
  useEffect(() => {
    const timer = setInterval(() => {
      for (const id of expandedConns) void ensureSchema(id, { force: true })
      for (const key of expandedDbs) {
        const cut = key.indexOf(":")
        if (cut <= 0) continue
        void ensureDbSchema(key.slice(0, cut), key.slice(cut + 1))
      }
    }, KEEP_FRESH_MS)
    return () => clearInterval(timer)
  }, [expandedConns, expandedDbs, ensureSchema, ensureDbSchema, KEEP_FRESH_MS])

  // Auto-load schema for any expanded connection that doesn't have one yet
  // (covers restore / stale state where "Loading." would otherwise stick).
  useEffect(() => {
    for (const id of expandedConns) {
      if (!connSchemas[id]) void ensureSchema(id)
    }
  }, [expandedConns, connSchemas, ensureSchema])

  useEffect(() => { schemaConnIdRef.current = schemaConnId }, [schemaConnId])

  useEffect(() => {
    for (const id of expandedConns) {
      const conn = conns.find((c) => c.id === id)
      if (conn?.provider === "Redis" && !redisDbs[id]) void loadRedisDatabases(id)
      // eslint-disable-next-line react-hooks/set-state-in-effect -- loading the connection's indices is the effect's job, like the schema loads above.
      if (conn?.provider === "Elasticsearch" && !esIndices[id]) void loadEsIndices(id, esSystemVisible.has(id))
      if (conn?.provider === "RabbitMq" && !rmqTree[id]) void loadRabbitMq(id)
      if (conn?.provider === "MongoDb" && !mongoDbs[id]) void loadMongoDatabases(id)
    }
  }, [expandedConns, conns, redisDbs, esIndices, loadRedisDatabases, loadEsIndices, esSystemVisible, rmqTree, loadRabbitMq, mongoDbs, loadMongoDatabases])

  /* ---------------------------------------------------------------- the grid */

  // The active tab carries its browseLimit/browsePage; patching them has to
  // move the ref, the state and the tab bar together, or the grid, the footer
  // and the poll would each see a different tab.
  const patchActiveTab = useCallback(
    (patch: Partial<DbTab>): DbTab | null => {
      const cur = activeTableRef.current
      if (!cur) return null
      const nextTab = { ...cur, ...patch }
      activeTableRef.current = nextTab
      setActiveTable(nextTab)
      setOpenTabs((prev) => prev.map((t) => (tabKey(t) === tabKey(cur) ? nextTab : t)))
      return nextTab
    },
    [setActiveTable, setOpenTabs]
  )

  const {
    setBrowseTable,
    browseResult,
    setBrowseResult,
    browseTotal,
    setBrowseTotal,
    browseLoading,
    browseData,
  } = useTableData({
    notifyDb,
    conns,
    activeTable,
    activeTableRef,
    selectedId,
    selectedConn,
    selectedIsReadOnly,
    schemaInfo,
    onClampPage: (page) => {
      const t = patchActiveTab({ browsePage: page })
      if (t) void browseData(t.connId, t.table, t.database, false, true)
    },
  })

  const refreshData = useCallback(async () => {
    if (!activeTable) return
    // The active tab owns its database; the selection does not. Polling from
    // the selection wrote another database's rows under this table's name.
    await browseData(activeTable.connId, activeTable.table, activeTable.database, false, true)
  }, [activeTable, browseData])

  useBackendRecovery(() => {
    void load()
    for (const id of expandedConns) void ensureSchema(id, { force: true })
    if (rightTab === "data" && activeTable && activeTable.kind === undefined) void refreshData()
  })

  // Committing a filter/sort set: session view state, page resets to 1,
  // the grid refetches against the server-side builder.
  const applyBrowse = useCallback(
    (next: { filters: BrowseFilter[]; sort: BrowseSort[]; manualCondition: string; manualEnabled: boolean }) => {
      const t = patchActiveTab({
        browseFilters: next.filters,
        browseSort: next.sort,
        manualCondition: next.manualCondition,
        manualEnabled: next.manualEnabled,
        browsePage: 1,
      })
      if (!t) return
      void browseData(t.connId, t.table, t.database, false, true)
    },
    [patchActiveTab, browseData]
  )

  // Header cycle: single-column sort, replaces whatever the panel had sorted.
  const cycleSortColumn = useCallback(
    (column: string) => {
      const cur = activeTableRef.current
      if (!cur) return
      const nextSort = toggleSortColumn(cur.browseSort ?? [], column)
      const t = patchActiveTab({ browseSort: nextSort, browsePage: 1 })
      if (!t) return
      void browseData(t.connId, t.table, t.database, false, true)
    },
    [patchActiveTab, browseData]
  )

  // Limit change resets the page; page change stays put. Both re-fetch, and
  // both touch only the active tab - the ref is updated inside patchActiveTab
  // before the fetch, so browseData reads the new window.
  const setBrowseLimit = useCallback(
    (limit: number) => {
      const t = patchActiveTab({ browseLimit: limit, browsePage: 1 })
      if (!t) return
      void browseData(t.connId, t.table, t.database, false, true)
    },
    [patchActiveTab, browseData]
  )

  const setBrowsePage = useCallback(
    (page: number) => {
      const t = patchActiveTab({ browsePage: Math.max(1, Math.floor(page)) })
      if (!t) return
      void browseData(t.connId, t.table, t.database, false, true)
    },
    [patchActiveTab, browseData]
  )

  // The footer renders the effective view of the tab on screen.
  const browseLimit = effectiveBrowseLimit(activeTable)
  const browsePage = effectiveBrowsePage(activeTable)

  const {
    pkNames,
    activeTableSchema,
    mutating,
    savingCell,
    editingCell,
    editValue,
    setEditValue,
    newRow,
    setNewRow,
    deleteRowTarget,
    setDeleteRowTarget,
    showReadOnlyDeleteDialog,
    setShowReadOnlyDeleteDialog,
    startEdit,
    cancelEdit,
    commitEdit,
    setCellValue,
    promptDeleteRow,
    confirmDeleteRow,
    submitNewRow,
  } = useTableMutations({
    notifyDb,
    browseResult,
    setBrowseResult,
    schemaInfo,
    activeTable,
    selectedId,
    selectedConn,
    selectedIsReadOnly,
    refreshData,
  })

  /* ------------------------------------------------------------------- tabs */

  const {
    selectTreeTable,
    activateTab,
    closeTab,
    closeOtherTabs,
    closeAllTabs,
  } = useExplorerTabs({
    browseData,
    ensureSchema,
    ensureDbSchema,
    fetchRedisPrefix,
    redisPages,
    connSchemasRef,
    dbSchemasRef,
    setConnSchemas,
    setDbSchemas,
    setSchemaInfo,
    setError,
    setBrowseTable,
    setBrowseResult,
    setBrowseTotal,
    setSelectedId,
    setSchemaConnId,
    setRedisInspect,
    setRedisInspectKey,
    setActiveTable,
    setOpenTabs,
    openTabs,
    activeTableRef,
    rightTabRef,
    autoScrollPendingRef,
  })

  /* ------------------------------------------------------------------- tree */

  const toggleConn = useCallback(
    (id: string) => {
      const wasExpanded = expandedConns.has(id)
      setExpandedConns((prev) => {
        const next = new Set(prev)
        if (wasExpanded) next.delete(id)
        else next.add(id)
        return next
      })
      if (!wasExpanded) void ensureSchema(id)
    },
    [expandedConns, ensureSchema]
  )

  const toggleEsConn = useCallback(
    (id: string) => {
      const wasExpanded = expandedConns.has(id)
      setExpandedConns((prev) => {
        const next = new Set(prev)
        if (wasExpanded) next.delete(id)
        else next.add(id)
        return next
      })
      if (!wasExpanded) void loadEsIndices(id, esSystemVisible.has(id))
    },
    [expandedConns, loadEsIndices, esSystemVisible]
  )

  const toggleDb = useCallback(
    (connId: string, database: string) => {
      const key = `${connId}:${database}`
      const wasExpanded = expandedDbs.has(key)
      setExpandedDbs((prev) => {
        const next = new Set(prev)
        if (wasExpanded) next.delete(key)
        else next.add(key)
        return next
      })
      if (!wasExpanded) void ensureDbSchema(connId, database)
    },
    [expandedDbs, ensureDbSchema]
  )

  const registerTreeItem = useCallback((key: string, el: HTMLButtonElement | null) => {
    treeItemRefs.current[key] = el
  }, [])

  // Auto-scroll the active table into view in the tree. Re-run when the tree
  // re-renders (schema loaded / connection expanded) so a previously selected
  // table is scrolled into view after restore, not only on fresh selection.
  useEffect(() => {
    if (!activeTable) return
    // Only auto-scroll on restore, not on manual selection
    if (!autoScrollPendingRef.current) return
    const key = activeTable.database
      ? `${activeTable.connId}:${activeTable.database}:${activeTable.table}`
      : `${activeTable.connId}:${activeTable.table}`
    let cancelled = false
    const scroll = () => {
      if (cancelled) return
      const el = treeItemRefs.current[key]
      const aside = asideRef.current
      if (el && aside) {
        // manual scroll is more reliable than scrollIntoView for nested
        // scroll containers
        requestAnimationFrame(() => {
          if (cancelled) return
          const el2 = treeItemRefs.current[key]
          const aside2 = asideRef.current
          if (el2 && aside2) {
            const asideRect = aside2.getBoundingClientRect()
            const elRect = el2.getBoundingClientRect()
            // offset of element relative to aside's scroll content
            const offset = elRect.top - asideRect.top + aside2.scrollTop
            const target = offset - aside2.clientHeight / 2 + el2.clientHeight / 2
            aside2.scrollTo({ top: Math.max(0, target), behavior: "smooth" })
            autoScrollPendingRef.current = false
          }
        })
      } else if (el) {
        el.scrollIntoView({ block: "nearest", behavior: "smooth" })
      }
    }
    scroll()
    const t1 = setTimeout(scroll, 50)
    const t2 = setTimeout(scroll, 250)
    const t3 = setTimeout(scroll, 600)
    return () => {
      cancelled = true
      clearTimeout(t1)
      clearTimeout(t2)
      clearTimeout(t3)
    }
  }, [activeTable, connSchemas, expandedConns])

  // Auto-scroll the active table tab into view in the (possibly overflowing) tab strip.
  useEffect(() => {
    const el = activeTabElRef.current
    if (el) {
      el.scrollIntoView({ block: "nearest", inline: "nearest", behavior: "smooth" })
    }
  }, [activeTable])

  /* --------------------------------------------------------- restore & keep */

  const restoredRef = useRef(false)
  // Gate for the persist effect below: it must never run before the restore
  // has applied its values to state, otherwise it rewrites localStorage with
  // the default empty state in the very commit the restore ran in (the
  // restore's setStates flush into the next render, but passive effects for
  // this commit still see the pre-restore values). A state flag flips in the
  // hydrated render itself, so the first persistable commit always carries
  // the restored state.
  const [hydrated, setHydrated] = useState(false)
  // Restore persisted explorer position after connections load
  useEffect(() => {
    if (loading || restoredRef.current) return
    restoredRef.current = true
    try {
      const params = new URLSearchParams(window.location.search)
      const urlConn = params.get("connectionId")
      const urlTable = params.get("table")
      const urlTab = params.get("tab") as "data" | "schema" | "sql" | "ddl" | null

      const raw = localStorage.getItem("db.explorer.state")
      const st = raw ? JSON.parse(raw) : null

      const connId = urlConn || st?.schemaConnId || st?.selectedId
      const tab = urlTab || st?.rightTab || "data"

      const savedTab = st?.activeTable ? sanitizePersistedTab(st.activeTable) : null
      const savedTabs = Array.isArray(st?.openTabs)
        ? (st.openTabs as unknown[]).map(sanitizePersistedTab).filter((t): t is DbTab => t !== null)
        : []
      // The session's committed state belongs to the tab it was saved for.
      // A URL that names a different table must not inherit filters written
      // for another table (a stale 'driver_id' filter broke the browse call).
      const savedForTable = (t: string | null, db: string | null): DbTab | null => {
        if (!connId || !t) return null
        const match = (x: DbTab | null): x is DbTab =>
          x !== null && x.connId === connId && x.table === t && (x.database ?? null) === (db ?? null)
        return savedTabs.find((x) => match(x)) ?? (match(savedTab) ? savedTab : null)
      }

      // eslint-disable-next-line react-hooks/set-state-in-effect -- restoring the saved explorer position is a one-shot hydrate from localStorage and the URL.
      if (st?.expandedConns) setExpandedConns(new Set(st.expandedConns))
      if (Array.isArray(st?.openTabs)) {
        const same = (a: DbTab, b: DbTab): boolean =>
          isSqlQueryTab(a) && isSqlQueryTab(b) ? a.table === b.table : tabKey(a) === tabKey(b)
        const unique = savedTabs.filter((t, i, all) => all.findIndex((x) => same(x, t)) === i)
        setOpenTabs(unique)
      }
      if (connId) {
        setSelectedId(connId)
        setSchemaConnId(connId)
        setExpandedConns((prev) => {
          const next = new Set(prev)
          next.add(connId)
          return next
        })
      }
      setRightTab(tab)

      const table = urlTable || savedTab?.table
      const database = params.get("database") || savedTab?.database || null
      const savedRedisForThisConn = savedTab?.kind === "redis" && savedTab.connId === connId
      const restoredKind = isRedisTab({ table }) || savedRedisForThisConn ? ("redis" as const) : undefined
      if (connId && table && restoredKind === "redis") {
        void (async () => {
          // The URL names the database, or the saved tab does. Only when
          // neither does is the list needed - and then it has to be read
          // before the tab opens, or the fallback "first database that holds
          // keys" can only ever be db0.
          const urlDb = params.get("redisDb")
          const savedDb = savedTab && savedTab.connId === connId ? savedTab : null
          let available = redisDbs[connId] ?? []
          if (parseRedisDb(urlDb) === null && typeof savedDb?.redisDb !== "number") {
            available = await fetchRedisDatabases(connId).catch(() => [] as RedisDbInfo[])
            setRedisDbs((prev) => ({ ...prev, [connId]: available }))
          }

          const db = pickRedisDb({ urlDb, savedTab: savedDb, connId, available })
          const restored: DbTab = { connId, table, database: null, kind: "redis", redisDb: db }
          setActiveTable(restored)
          activeTableRef.current = restored
          setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(restored)) ? prev : [...prev, restored]))
          // Reloading used to restore the db selection but leave the card empty,
          // so a refresh looked like the browser had lost the keys.
          void fetchRedisPrefix(connId, db, "")
        })()
      } else if (connId && savedTab?.kind === "mongo-collection" && savedTab.connId === connId) {
        // A MongoDB collection tab lives in localStorage only, like an Elasticsearch index tab.
        const restored = savedTab
        setActiveTable(restored)
        activeTableRef.current = restored
        setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(restored)) ? prev : [...prev, restored]))
      } else if (connId && table && savedTab?.kind === "elasticsearch-index" && savedTab.connId === connId) {
        // An Elasticsearch index tab is in-memory + localStorage only: no URL
        // state, so the restore path is localStorage, not the address bar.
        const restored: DbTab = { connId, table, kind: "elasticsearch-index", index: savedTab.index ?? "" }
        setActiveTable(restored)
        activeTableRef.current = restored
        setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(restored)) ? prev : [...prev, restored]))
      } else if (connId && table && (
        savedTabs.some((x) => isSqlQueryTab(x) && x.table === table && x.connId === connId) ||
        savedTab?.kind === "sql-query" ||
        /^New SQL \d+$/.test(table)
      )) {
        const savedSql = savedTabs.find((x) => isSqlQueryTab(x) && x.table === table && x.connId === connId)
        const restored: DbTab = {
          connId,
          table,
          kind: "sql-query",
          sqlFileId: savedSql?.sqlFileId ?? savedTab?.sqlFileId,
        }
        setActiveTable(restored)
        activeTableRef.current = restored
        setOpenTabs((prev) => (prev.some((t) => tabKey(t) === tabKey(restored)) ? prev : [...prev, restored]))
        setRightTab("sql")
      } else if (connId && table) {
        autoScrollPendingRef.current = true
        // URL overrides localStorage for the active tab's committed filter set;
        // other tabs come back from localStorage as-is. The stored set only
        // applies to the tab it was committed for - never cross-table.
        const urlBrowse = parseBrowseParam(params.get("browse"))
        const tableSaved = savedForTable(table, database ?? null)
        const restored: DbTab = {
          connId,
          table,
          database: database ?? null,
          browseFilters: urlBrowse?.filters ?? tableSaved?.browseFilters,
          browseSort: urlBrowse?.sort ?? tableSaved?.browseSort,
          manualCondition: urlBrowse?.manualCondition ?? tableSaved?.manualCondition,
          manualEnabled: urlBrowse?.manualEnabled ?? tableSaved?.manualEnabled,
          filterOpen: tableSaved?.filterOpen,
        }
        setActiveTable(restored)
        activeTableRef.current = restored
        setOpenTabs((prev) =>
          prev.some(
            (t) => t.connId === connId && t.table === table && (t.database ?? null) === (database ?? null)
          )
            ? prev
            : [...prev, restored]
        )
        setBrowseTable(table)
        if (database) {
          setExpandedDbs((prev) => {
            const next = new Set(prev)
            next.add(`${connId}:${database}`)
            return next
          })
        }
        void (async () => {
          // backend (possibly cached) is the source of truth now
          if (database) {
            void ensureDbSchema(connId, database)
          } else {
            void ensureSchema(connId)
          }
          if (tab === "data") {
            void browseData(connId, table, database)
          }
        })()
      }
    } catch {
      // ignore
    }
    setHydrated(true)
  }, [loading])

  // Persist explorer position (only after hydration, so the mount commit and
  // the restore commit never write the pre-restore default state to storage)
  useEffect(() => {
    if (!hydrated) return
    try {
      localStorage.setItem(
        "db.explorer.state",
        JSON.stringify({
          expandedConns: Array.from(expandedConns),
          rightTab,
          selectedId,
          schemaConnId,
          activeTable: activeTable ? persistableTab(activeTable) : null,
          openTabs: openTabs.map(persistableTab),
          sort: connSort,
          order: connOrder,
          group: connGroup,
          esGroupByDate,
          treeWidth,
        })
      )
      const params = new URLSearchParams()
      if (schemaConnId) params.set("connectionId", schemaConnId)
      // The Elasticsearch index tab is in-memory + localStorage only: it never
      // writes the address bar, so a copied link stays a SQL/Redis one.
      if (activeTable?.table && !isElasticsearchIndexTab(activeTable) && !isRabbitMqVhostTab(activeTable) && !isMongoCollectionTab(activeTable)) params.set("table", activeTable.table)
      if (activeTable?.database && !isMongoCollectionTab(activeTable)) params.set("database", activeTable.database)
      if (rightTab) params.set("tab", rightTab)
      const browseParam = serializeBrowseParam({
        filters: activeTable?.browseFilters ?? [],
        sort: activeTable?.browseSort ?? [],
        manualCondition: activeTable?.manualCondition ?? "",
        manualEnabled: activeTable?.manualEnabled !== false,
      })
      if (browseParam) params.set("browse", browseParam)
      // The chosen pair travels in the URL only when it differs from the
      // default, so a shared link stays as short as it was before sorting
      // existed.
      if (connSort !== DEFAULT_CONN_SORT || connOrder !== DEFAULT_CONN_ORDER) {
        params.set("sort", connSort)
        params.set("order", connOrder)
      }
      // Like the sort pair: a non-default grouping travels in the URL so a
      // shared link opens the same arrangement.
      if (connGroup !== DEFAULT_CONN_GROUP) params.set("group", connGroup)
      // The Redis panel's db selection is part of the view, so it belongs in
      // the URL: without it a refresh dropped back to db0 while the tree above
      // still showed the keys of the db that was actually selected.
      if (isRedisTab(activeTable)) params.set("redisDb", String(activeTable?.redisDb ?? 0))
      const qs = params.toString()
      window.history.replaceState(null, "", qs ? "?" + qs : window.location.pathname)
    } catch {
      // ignore
    }
  }, [hydrated, expandedConns, rightTab, selectedId, schemaConnId, activeTable, openTabs, connSort, connOrder, connGroup, esGroupByDate, treeWidth])

  /* ------------------------------------------------------------- connection */

  const removeConnection = useCallback(
    async (id: string) => {
      await apiFetch<unknown>(API + "/" + id, { method: "DELETE" })
      await load()
    },
    [load]
  )

  const testConnectionCreate = useCallback(async () => {
    if (createPortInvalid) {
      notifyDb("error", "Port must be a number between 1 and 65535.")
      return
    }
    setCreateTesting(true)
    setCreateTestResult(null)
    try {
      const result = await apiFetch<{ ok: boolean; message: string; latencyMs: number }>(API + "/test-connection", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(createPayload()),
      })
      setCreateTestResult(result)
    } catch (e: unknown) {
      setCreateTestResult({ ok: false, message: e instanceof Error ? e.message : "failed", latencyMs: 0 })
    } finally {
      setCreateTesting(false)
    }
  }, [createPortInvalid, createPayload, notifyDb])

  const testConnectionEdit = useCallback(async () => {
    const body = editPayload()
    if (!edit || !body) return
    if (editPortInvalid) {
      notifyDb("error", "Port must be a number between 1 and 65535.")
      return
    }
    setEditTesting(true)
    setEditTestResult(null)
    try {
      let result: { ok: boolean; message: string; latencyMs: number }
      if (edit.mode === "raw") {
        if (edit.connStr.trim() !== "") {
          result = await apiFetch<{ ok: boolean; message: string; latencyMs: number }>(API + "/test-connection", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
              name: edit.name,
              provider: edit.provider,
              connectionString: edit.connStr,
              environment: edit.environment,
              allowAgentMutations: edit.allowAgentMutations,
              requireApprovalForMutations: edit.requireApprovalForMutations,
            }),
          })
        } else {
          result = await apiFetch<{ ok: boolean; message: string; latencyMs: number }>(API + "/" + edit.id + "/test", { method: "POST" })
        }
      } else {
        // The edited fields are layered over the stored connection on the
        // server, so a blank password keeps the stored one.
        result = await apiFetch<{ ok: boolean; message: string; latencyMs: number }>(API + "/" + edit.id + "/test", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ manual: body.manual }),
        })
      }
      setEditTestResult(result)
    } catch (e: unknown) {
      setEditTestResult({ ok: false, message: e instanceof Error ? e.message : "failed", latencyMs: 0 })
    } finally {
      setEditTesting(false)
    }
  }, [edit, editPayload, editPortInvalid, notifyDb])

  const submitCreate = useCallback(async () => {
    if (createPortInvalid) {
      notifyDb("error", "Port must be a number between 1 and 65535.")
      return
    }
    try {
      await apiFetch<unknown>(API, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(createPayload()),
      })
      setShowCreate(false)
      resetCreate()
      await load()
    } catch (e: unknown) {
      notifyDb("error", e instanceof Error ? e.message : "create failed")
    }
  }, [createPortInvalid, notifyDb, createPayload, resetCreate, load])

  const submitEdit = useCallback(async () => {
    const body = editPayload()
    if (!body) return
    if (editPortInvalid) {
      notifyDb("error", "Port must be a number between 1 and 65535.")
      return
    }
    try {
      await apiFetch<unknown>(API + "/" + edit?.id, {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
      })
      closeEdit()
      await load()
    } catch (e: unknown) {
      notifyDb("error", e instanceof Error ? e.message : "update failed")
    }
  }, [editPayload, editPortInvalid, edit, notifyDb, closeEdit, load])

  /**
   * The databases on the server the create form points at. The credentials
   * are not saved yet, so this asks the backend to read them off the server
   * with what was just typed.
   */
  const loadCreateDatabases = useCallback(async (): Promise<string[]> => {
    const data = await apiFetch<unknown>(API + "/list-databases", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(createPayload()),
    })
    return Array.isArray(data) ? data : []
  }, [createPayload])

  /**
   * The databases on the server the edited connection points at. The stored
   * password is not in the form, so the backend layers the entered fields over
   * the stored connection.
   */
  const loadEditDatabases = useCallback(async (): Promise<string[]> => {
    if (!edit) return []
    const data = await apiFetch<unknown>(API + "/" + edit.id + "/databases", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ manual: editPayload()?.manual }),
    })
    return Array.isArray(data) ? data : []
  }, [edit, editPayload])

  /* ---------------------------------------------------------------- the SQL */

  const runQuery = useCallback(async () => {
    if (!selectedId) return
    setQLoading(true)
    setQResult(null)
    try {
      const trimmed = sql.trim()
      if (/^\s*(insert|update|delete|create|alter|drop|truncate|replace)\b/i.test(trimmed)) {
        if (selectedIsReadOnly) {
          notifyDb("error", "Read-only connection", "This connection is read-only, so data changes are disabled.")
          return
        }
        const data = await apiFetch<{ affectedRows: number; truncated: boolean }>(API + "/" + selectedId + "/mutate", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ sql: trimmed, maxAffectedRows: 1000, database: activeTable?.database ?? null }),
        })
        setQResult({
          columns: ["affectedRows", "truncated"],
          rows: [[data.affectedRows, data.truncated]],
          truncated: false,
        })
        return
      }
      let finalSql = trimmed
      if (!/\blimit\b/i.test(finalSql)) {
        finalSql = finalSql.replace(/;?\s*$/, "") + " LIMIT 100"
      }
      const qData = await apiFetch<QueryResult>(API + "/" + selectedId + "/query", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ sql: finalSql, maxRows: 100, database: activeTable?.database ?? null }),
      })
      setQResult(qData)
      if (qData.fromCache) {
        const conn = conns.find((c) => c.id === selectedId)
        notifyDb(
          "warning",
          "Cached result",
          `${conn?.name ?? selectedId}: database unavailable, showing snapshot from ${qData.cachedAt ?? "earlier"}`
        )
      }
    } catch (e: unknown) {
      const msg = e instanceof Error ? e.message : "query failed"
      const conn = conns.find((c) => c.id === selectedId)
      notifyDb("error", "Query failed", `${conn?.name ?? selectedId}: ${msg}`)
    } finally {
      setQLoading(false)
    }
  }, [selectedId, sql, selectedIsReadOnly, activeTable, notifyDb, conns])

  /* ------------------------------------------------------------------- DDL */

  // The kind is already in the schema snapshot; the DDL panel only needs to
  // say it, not fetch it again.
  const ddlKind = activeTable
    ? ((activeTable.database ? dbSchemas[`${activeTable.connId}:${activeTable.database}`] : connSchemas[activeTable.connId])
        ?.tables?.find((t) => t.name === activeTable.table)?.kind ?? null)
    : null

  const loadDdl = useCallback(async () => {
    const tab = activeTable
    if (!tab) return
    const conn = conns.find((c) => c.id === tab.connId)
    if (!conn || conn.provider === "Redis" || conn.provider === "Elasticsearch" || conn.provider === "RabbitMq" || conn.provider === "MongoDb") return
    const provider = conn.provider as Provider

    // Only the newest request may write: switching tables or tabs while a
    // statement is being read must not replace it with the older answer.
    const seq = ++ddlSeqRef.current
    const schema = tab.database ? dbSchemas[`${tab.connId}:${tab.database}`] : connSchemas[tab.connId]
    const found = schema?.tables?.find((t) => t.name === tab.table) ?? null
    const sql = ddlSqlFor(provider, tab.table)

    if (!sql) {
      if (!found) {
        setDdlText("")
        setDdlError("The definition is not in the cached schema. Refresh the connection and retry.")
        return
      }
      setDdlText(ddlFromSchema(provider, found))
      setDdlError(null)
      return
    }

    setDdlLoading(true)
    setDdlError(null)
    try {
      const result = await apiFetch<QueryResult>(API + "/" + tab.connId + "/query", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ sql, maxRows: 1, database: tab.database ?? null }),
      })
      if (seq !== ddlSeqRef.current) return
      const statement = ddlFromQueryResult(provider, result)
      setDdlText(statement || "The database did not return a definition for this table.")
    } catch (e: unknown) {
      if (seq !== ddlSeqRef.current) return
      setDdlText("")
      setDdlError(e instanceof Error ? e.message : "Failed to read the table definition.")
    } finally {
      if (seq === ddlSeqRef.current) setDdlLoading(false)
    }
  }, [activeTable, conns, connSchemas, dbSchemas])

  useEffect(() => {
    if (rightTab !== "ddl" || !activeTable) return
    let isMounted = true
    const fetchDdl = async () => {
      if (isMounted) await loadDdl()
    }
    void fetchDdl()
    return () => { isMounted = false }
  }, [rightTab, activeTable, loadDdl, ddlNonce])

  /* ---------------------------------------------------------------- import */

  const doImport = useCallback(async () => {
    await apiFetch<unknown>(API + "/import", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ settingsKeys: selectedKeys }),
    })
    setSelectedKeys([])
    setDetected([])
    setShowImportConfirm(false)
    await load()
  }, [selectedKeys, load])

  const openImportConfirm = useCallback(() => {
    if (selectedKeys.length === 0) return
    setShowImportConfirm(true)
  }, [selectedKeys])

  /* ----------------------------------------------------------------- picker */

  const openPicker = useCallback((target: "create" | "edit") => {
    setPickerTarget(target)
    setShowPicker(true)
  }, [])

  /** Create a server-side query file and open it as a top-level SQL tab. */
  const createStandaloneSql = useCallback(async () => {
    try {
      const firstConn = conns.find((c) => c.provider === "Sqlite" || c.provider === "MySql" || c.provider === "PostgreSql")
      const created = await apiFetch<SqlFileRow>("/api/db/sql-files", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          name: "",
          sql: "SELECT 1",
          connectionId: firstConn?.id ?? null,
          database: null,
          expectedVersion: null,
          source: "new",
        }),
      })
      const tab: DbTab = { connId: firstConn?.id ?? "", table: created.name, kind: "sql-query", sqlFileId: created.id }
      setOpenTabs((prev) => (
        prev.some((t) => isSqlQueryTab(t) && t.table === tab.table) ? prev : [...prev, tab]
      ))
      setActiveTable(tab)
      activeTableRef.current = tab
      setRightTab("sql")
    } catch (e) {
      notifyDb("error", "Could not create SQL query", e instanceof Error ? e.message : "request failed")
    }
  }, [conns, notifyDb, setOpenTabs, setActiveTable, activeTableRef, setRightTab])

  /* ----------------------------------------------------------------- render */

  return (
    // Horizontal wheel/swipe over this page must not chain to the browser
    // viewport: the wide data grid is scrollable, and overscrolling past its
    // edge makes the browser show its back/forward navigation affordance.
    <div className="flex h-screen flex-col overflow-hidden overscroll-x-none">
      <div className="shrink-0">
        <DashboardHeader label="Databases">
          <Button
            size="sm"
            onClick={() => { if (showCreate) { setShowCreate(false) } else { resetCreate(); setShowCreate(true) } }}
          >
            <Plus className="mr-2 size-4" /> New connection
          </Button>

          <Button
            variant="outline"
            size="sm"
            onClick={() => { void createStandaloneSql() }}
            title="Create a standalone SQL query tab"
          >
            <Plus className="mr-2 size-4" /> New SQL
          </Button>

          <Button
            variant="outline"
            size="sm"
            onClick={() => {
              void load()
              for (const id of expandedConns) {
                void ensureSchema(id, { force: true, bypass: true })
                const conn = conns.find((c) => c.id === id)
                if (conn?.provider === "Redis") void loadRedisDatabases(id)
                if (conn?.provider === "Elasticsearch") void loadEsIndices(id, esSystemVisible.has(id))
                if (conn?.provider === "MongoDb") {
                  void loadMongoDatabases(id)
                  for (const key of Object.keys(mongoCollections)) {
                    if (key.startsWith(`${id}:`)) void loadMongoCollections(id, key.slice(id.length + 1))
                  }
                }
              }
            }}
          >
            <RefreshCw className="mr-2 size-4" />
            <span className="hidden sm:inline-block">Refresh</span>
          </Button>
        </DashboardHeader>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-4 overflow-hidden p-4 pt-2">
        {error ? <p className="text-sm text-destructive">{error}</p> : null}

        <DetectedConnectionsCard
          detected={detected}
          selectedKeys={selectedKeys}
          onToggleKey={(settingsKey, selected) => {
            if (selected) setSelectedKeys([...selectedKeys, settingsKey])
            else setSelectedKeys(selectedKeys.filter((k) => k !== settingsKey))
          }}
          onImport={openImportConfirm}
        />

        <ExplorerPanels
          conns={conns}
          expandedConns={expandedConns}
          expandedDbs={expandedDbs}
          connSchemas={connSchemas}
          dbSchemas={dbSchemas}
          ensureSchema={(id) => { void ensureSchema(id) }}
          ensureDbSchema={(id, database) => { void ensureDbSchema(id, database) }}
          sqlTableRequest={sqlTableRequest}
          onCreateStandaloneSql={() => { void createStandaloneSql() }}
          redisDbs={redisDbs}
          esIndices={esIndices}
          esDocCounts={esDocCounts}
          onLoadEsCounts={loadEsCounts}
          esSystemVisible={esSystemVisible}
          onToggleEsSystem={toggleEsSystem}
          isEsGrouped={isEsGrouped}
          onToggleEsGroupByDate={toggleEsGroupByDate}
          onToggleEsConn={toggleEsConn}
          onOpenEsIndex={openEsIndex}
          rmqTree={rmqTree}
          rmqViews={rmqViews}
          onRmqViewChange={setRmqView}

          onToggleRabbitMqConn={toggleRabbitMqConn}
          onOpenRabbitMqVhost={openRabbitMqVhost}
          mongoDbs={mongoDbs}
          mongoCollections={mongoCollections}
          mongoOpenDbs={mongoOpenDbs}
          onToggleMongoConn={toggleMongoConn}
          onRetryMongoConn={(id) => { void loadMongoDatabases(id) }}
          onToggleMongoDb={toggleMongoDb}
          onOpenMongoCollection={openMongoCollection}


          activeTable={activeTable}
          openTabs={openTabs}
          onActivateTab={(idx) => {
            const tab = openTabs[idx]
            if (tab && isSqlQueryTab(tab)) {
              setActiveTable(tab)
              activeTableRef.current = tab
              setRightTab("sql")
              return
            }
            activateTab(idx)
          }}
          onCloseTab={closeTab}
          onTabContextMenu={(e, idx) => {
            e.preventDefault()
            setTabCtxMenu({ x: e.clientX, y: e.clientY, idx })
          }}
          rightTab={rightTab}
          ddlText={ddlText}
          ddlLoading={ddlLoading}
          ddlError={ddlError}
          ddlKind={ddlKind}
          onDdlRetry={() => setDdlNonce((n) => n + 1)}
          connSort={connSort}
          connOrder={connOrder}
          connGroup={connGroup}
          onConnGroupChange={setConnGroup}
          loading={loading}
          isFading={isListFading}
          schemaConnId={schemaConnId}
          schemaInfo={schemaInfo}
          schemaLoading={schemaLoading}
          selectedId={selectedId}
          selectedIsReadOnly={selectedIsReadOnly}
          selectedIsRedis={selectedIsRedis}
          browseResult={browseResult}
          browseTotal={browseTotal}
          browseLoading={browseLoading}
          browseLimit={browseLimit}
          browsePage={browsePage}
          onBrowseLimitChange={setBrowseLimit}
          onBrowsePageChange={setBrowsePage}
          browseFilters={activeTable?.browseFilters}
          browseSort={activeTable?.browseSort}
          manualCondition={activeTable?.manualCondition}
          manualEnabled={activeTable?.manualEnabled}
          filterOpen={activeTable?.filterOpen ?? false}
          onFilterOpenChange={(open) => patchActiveTab({ filterOpen: open })}
          onApplyBrowse={applyBrowse}
          onCycleSortColumn={cycleSortColumn}
          mutating={mutating}
          editingCell={editingCell}
          editValue={editValue}
          savingCell={savingCell}
          newRow={newRow}
          pkNames={pkNames}
          sql={sql}
          qResult={qResult}
          qLoading={qLoading}
          activeRedisDb={activeRedisDb}
          redisPrefix={redisPrefix}
          redisRootPrefix={redisRootPrefix}
          redisPages={redisPages}
          redisExpanded={redisExpanded}
          redisInspectKey={redisInspectKey}
          redisLoading={redisLoading}
          redisInspect={redisInspect}
          redisInspectOpen={redisInspectOpen}
          redisDeleteTarget={redisDeleteTarget}
          redisDeleteOpen={redisDeleteOpen}
          redisPreview={redisPreview}
          redisPreviewLoading={redisPreviewLoading}
          redisMutating={redisMutating}
          redisPrefixPreviewOpen={redisPrefixPreviewOpen}
          redisPrefixPreviewTarget={redisPrefixPreviewTarget}
          esInspect={esInspect}
          onEsInspectChange={setEsInspect}
          isWide={isWide}
          treeWidth={resolveTreeWidth(treeWidth, isWideScreen)}
          onTreeWidthChange={setTreeWidth}
          retryLabel={retryLabel}
          onSortChange={setConnSort}
          onOrderChange={setConnOrder}
          onToggleConn={toggleConn}
          onToggleRedisConn={toggleRedisConn}
          onToggleDb={toggleDb}
          onSelectTreeTable={selectTreeTable}
          onOpenRedisDb={openRedisDb}
          onTreeContextMenu={(e, connId, table, database) => {
            e.preventDefault()
            setTreeCtxMenu({ x: e.clientX, y: e.clientY, connId, table, database })
          }}
          onRegisterTreeItem={registerTreeItem}
          onRightTabChange={setRightTab}
          onSchemaTableSelect={(table) => {
            setActiveTable({ connId: schemaConnId!, table })
            setBrowseTable(table)
            setRightTab("schema")
          }}
          onRefreshData={() => { void refreshData() }}
          onAddRow={() => {
            if (browseResult) setNewRow(Object.fromEntries(browseResult.columns.map((c) => [c, ""])))
          }}
          onStartEdit={startEdit}
          onEditValueChange={setEditValue}
          onCommitEdit={commitEdit}
          onCancelEdit={cancelEdit}
          onNewRowChange={setNewRow}
          onSubmitNewRow={submitNewRow}
          onPromptDeleteRow={promptDeleteRow}
          onCellContextMenu={(e, row, col) => {
            // keep the menu inside the viewport
            const menuW = 200
            const menuH = 200
            const x = Math.min(e.clientX, window.innerWidth - menuW - 8)
            const y = Math.min(e.clientY, window.innerHeight - menuH - 8)
            setCellCtxMenu({ x: Math.max(8, x), y: Math.max(8, y), row, col })
          }}
          onSqlChange={setSql}
          onRunQuery={() => { void runQuery() }}
          onPrefixChange={setRedisPrefix}
          onBrowsePrefix={browseRedisPrefix}
          onRootPrefix={rootRedisPrefix}
          onTogglePrefix={toggleRedisPrefix}
          onSelectKey={selectRedisKey}
          onLoadMore={loadMoreRedis}
          onCollapseAll={collapseRedis}
          onCloseInspect={() => {
            setRedisInspect(null)
            setRedisInspectKey("")
            setRedisInspectOpen(false)
          }}
          onInspectOpenChange={setRedisInspectOpen}
          onDeleteTargetChange={setRedisDeleteTarget}
          onDeleteOpenChange={setRedisDeleteOpen}
          onPrefixPreviewOpenChange={setRedisPrefixPreviewOpen}
          onPreviewPrefix={previewRedisPrefix}
          onConfirmDeleteKey={deleteRedisKey}
          onConfirmDeletePrefix={deleteRedisPrefix}
          redisAutoRefresh={redisAutoRefresh}
          redisAutoRefreshMs={redisAutoRefreshMs}
          onAutoRefreshChange={setRedisAutoRefresh}
          onAutoRefreshMsChange={setRedisAutoRefreshMs}
        />

        {treeCtxMenu ? (
          <TreeContextMenu
            menu={treeCtxMenu}
            onOpenData={() => {
              if (treeCtxMenu.table) {
                void selectTreeTable(treeCtxMenu.connId, treeCtxMenu.table, treeCtxMenu.database)
              }
            }}
            onQueryTable={() => {
              if (!treeCtxMenu.table) return
              setSqlTableRequest({
                table: treeCtxMenu.table,
                connId: treeCtxMenu.connId,
                database: treeCtxMenu.database ?? null,
                nonce: Date.now(),
              })
              setSelectedId(treeCtxMenu.connId)
              setRightTab("sql")
            }}
            onEditConnection={() => {
              const c = conns.find((x) => x.id === treeCtxMenu.connId)
              if (c) openEdit(c)
            }}
            onRefreshSchema={() => { void loadSchema(treeCtxMenu.connId) }}
            onDeleteConnection={() => {
              const c = conns.find((x) => x.id === treeCtxMenu.connId)
              if (c) setDeletingConn(c)
            }}
            onClose={() => setTreeCtxMenu(null)}
          />
        ) : null}

        {tabCtxMenu ? (
          <TabContextMenu
            menu={tabCtxMenu}
            onCloseTab={() => closeTab(tabCtxMenu.idx)}
            onCloseOtherTabs={() => closeOtherTabs(tabCtxMenu.idx)}
            onCloseAllTabs={closeAllTabs}
            onClose={() => setTabCtxMenu(null)}
          />
        ) : null}

        {cellCtxMenu && browseResult ? (
          <CellContextMenu
            menu={cellCtxMenu}
            column={browseResult.columns[cellCtxMenu.col] ?? ""}
            value={browseResult.rows[cellCtxMenu.row]?.[cellCtxMenu.col]}
            isDateTime={
              (activeTableSchema?.columns?.find((c) => c.name === browseResult.columns[cellCtxMenu.col])?.dataType ?? "")
                .toLowerCase()
                .includes("date") ||
              (activeTableSchema?.columns?.find((c) => c.name === browseResult.columns[cellCtxMenu.col])?.dataType ?? "")
                .toLowerCase()
                .includes("time")
            }
            isPrimaryKey={pkNames.includes(browseResult.columns[cellCtxMenu.col] ?? "")}
            mutating={mutating}
            selectedIsReadOnly={selectedIsReadOnly}
            fromCache={!!browseResult.fromCache}
            notifyDb={notifyDb}
            onCopyValue={() => {}}
            onSetNow={() => { void setCellValue(cellCtxMenu.row, cellCtxMenu.col, "now") }}
            onSetNull={() => { void setCellValue(cellCtxMenu.row, cellCtxMenu.col, null) }}
            onSetEmpty={() => { void setCellValue(cellCtxMenu.row, cellCtxMenu.col, "") }}
            onClose={() => setCellCtxMenu(null)}
          />
        ) : null}

        {showCreate ? (
          <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 px-4">
            <div className="flex h-[34rem] max-h-[92vh] w-full max-w-2xl flex-col rounded-lg border border-border bg-background p-4 shadow-lg">
              <ConnectionForm
                provider={create.provider}
                mode={create.mode}
                host={create.host}
                port={create.port}
                database={create.database}
                username={create.username}
                password={create.password}
                filePath={create.filePath}
                connStr={create.connStr}
                title="New connection"
                environment={create.environment}
                portInvalid={createPortInvalid}
                ready={createReady}
                testing={createTesting}
                testResult={createTestResult}
                showMutationOptions
                name={createEffectiveName}
                group={create.group}
                groupOptions={groupOptions}
                readOnly={create.readOnly}
                allowAgentInsert={create.allowAgentInsert}
                allowAgentUpdate={create.allowAgentUpdate}
                allowAgentDelete={create.allowAgentDelete}
                allowAgentDdl={create.allowAgentDdl}
                allowAgentDrop={create.allowAgentDrop}
                onReadOnlyChange={(value) => setCreate((prev) => ({ ...prev, readOnly: value }))}
                onAllowAgentInsertChange={(value) => setCreate((prev) => ({ ...prev, allowAgentInsert: value }))}
                onAllowAgentUpdateChange={(value) => setCreate((prev) => ({ ...prev, allowAgentUpdate: value }))}
                onAllowAgentDeleteChange={(value) => setCreate((prev) => ({ ...prev, allowAgentDelete: value }))}
                onAllowAgentDdlChange={(value) => setCreate((prev) => ({ ...prev, allowAgentDdl: value }))}
                onAllowAgentDropChange={(value) => setCreate((prev) => ({ ...prev, allowAgentDrop: value }))}
                allowRabbitMqPublish={create.allowRabbitMqPublish}
                allowRabbitMqConsume={create.allowRabbitMqConsume}
                onAllowRabbitMqPublishChange={(value) => setCreate((prev) => ({ ...prev, allowRabbitMqPublish: value }))}
                onAllowRabbitMqConsumeChange={(value) => setCreate((prev) => ({ ...prev, allowRabbitMqConsume: value }))}
                showIndicesAsDataViews={create.showIndicesAsDataViews}
                onShowIndicesAsDataViewsChange={(value) => setCreate((prev) => ({ ...prev, showIndicesAsDataViews: value }))}
                dataViews={create.dataViews}
                onDataViewsChange={(value) => setCreate((prev) => ({ ...prev, dataViews: value }))}
                onNameChange={(value) =>
                  setCreate((prev) => ({ ...prev, name: value, nameEdited: value.trim() !== "" }))
                }
                onGroupChange={(value) => setCreate((prev) => ({ ...prev, group: value }))}
                onEnvironmentChange={(value) => setCreate((prev) => ({ ...prev, environment: value }))}
                onProviderChange={changeCreateProvider}
                onModeChange={(mode) => setCreate((prev) => ({ ...prev, mode }))}
                onHostChange={(value) => setCreate((prev) => ({ ...prev, host: value }))}
                onPortChange={(value) => setCreate((prev) => ({ ...prev, port: value }))}
                onDatabaseChange={(value) => setCreate((prev) => ({ ...prev, database: value }))}
                onUsernameChange={(value) => setCreate((prev) => ({ ...prev, username: value }))}
                onPasswordChange={(value) => setCreate((prev) => ({ ...prev, password: value }))}
                onFilePathChange={(value) => setCreate((prev) => ({ ...prev, filePath: value }))}
                onConnStrChange={(value) => setCreate((prev) => ({ ...prev, connStr: value }))}
                onAllowAgentMutationsChange={() => {}}
                onRequireApprovalChange={() => {}}
                onBrowseFile={() => { void openPicker("create") }}
                onTest={() => { void testConnectionCreate() }}
                onSubmit={() => { void submitCreate() }}
                onCancel={() => setShowCreate(false)}
                loadDatabases={loadCreateDatabases}
                serverKey={createServerKey}
              />
            </div>
          </div>
        ) : null}

        {edit ? (
          <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/40 px-4">
            <div className="flex h-[34rem] max-h-[92vh] w-full max-w-2xl flex-col rounded-lg border border-border bg-background p-4 shadow-lg">
              <ConnectionForm
                provider={edit.provider}
                providerLocked
                passwordKeepsStored
                mode={edit.mode}
                host={edit.host}
                port={edit.port}
                database={edit.database}
                username={edit.username}
                password={edit.password}
                filePath={edit.filePath}
                connStr={edit.connStr}
                title={`Edit connection · ${edit.name}`}
                environment={edit.environment}
                portInvalid={editPortInvalid}
                ready={editReady}
                testing={editTesting}
                testResult={editTestResult}
                showMutationOptions
                allowAgentMutations={edit.allowAgentMutations}
                requireApprovalForMutations={edit.requireApprovalForMutations}
                allowRedisSet={edit.allowRedisSet}
                allowRedisExpire={edit.allowRedisExpire}
                allowRedisDelete={edit.allowRedisDelete}
                name={edit.name}
                group={edit.group}
                groupOptions={groupOptions}
                readOnly={edit.readOnly}
                allowAgentInsert={edit.allowAgentInsert}
                allowAgentUpdate={edit.allowAgentUpdate}
                allowAgentDelete={edit.allowAgentDelete}
                allowAgentDdl={edit.allowAgentDdl}
                allowAgentDrop={edit.allowAgentDrop}
                onReadOnlyChange={(value) => setEdit((prev) => (prev ? { ...prev, readOnly: value } : prev))}
                onAllowAgentInsertChange={(value) => setEdit((prev) => (prev ? { ...prev, allowAgentInsert: value } : prev))}
                onAllowAgentUpdateChange={(value) => setEdit((prev) => (prev ? { ...prev, allowAgentUpdate: value } : prev))}
                onAllowAgentDeleteChange={(value) => setEdit((prev) => (prev ? { ...prev, allowAgentDelete: value } : prev))}
                onAllowAgentDdlChange={(value) => setEdit((prev) => (prev ? { ...prev, allowAgentDdl: value } : prev))}
                onAllowAgentDropChange={(value) => setEdit((prev) => (prev ? { ...prev, allowAgentDrop: value } : prev))}
                allowRabbitMqPublish={edit.allowRabbitMqPublish}
                allowRabbitMqConsume={edit.allowRabbitMqConsume}
                onAllowRabbitMqPublishChange={(value) => setEdit((prev) => (prev ? { ...prev, allowRabbitMqPublish: value } : prev))}
                onAllowRabbitMqConsumeChange={(value) => setEdit((prev) => (prev ? { ...prev, allowRabbitMqConsume: value } : prev))}
                showIndicesAsDataViews={edit.showIndicesAsDataViews}
                onShowIndicesAsDataViewsChange={(value) => setEdit((prev) => (prev ? { ...prev, showIndicesAsDataViews: value } : prev))}
                dataViews={edit.dataViews}
                onDataViewsChange={(value) => setEdit((prev) => (prev ? { ...prev, dataViews: value } : prev))}


                onNameChange={(value) => setEdit((prev) => (prev ? { ...prev, name: value } : prev))}
                onGroupChange={(value) => setEdit((prev) => (prev ? { ...prev, group: value } : prev))}
                onEnvironmentChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, environment: value } : prev))
                }
                onProviderChange={() => {}}
                onModeChange={(mode) => setEdit((prev) => (prev ? { ...prev, mode } : prev))}
                onHostChange={(value) => setEdit((prev) => (prev ? { ...prev, host: value } : prev))}
                onPortChange={(value) => setEdit((prev) => (prev ? { ...prev, port: value } : prev))}
                onDatabaseChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, database: value } : prev))
                }
                onUsernameChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, username: value } : prev))
                }
                onPasswordChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, password: value } : prev))
                }
                onFilePathChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, filePath: value } : prev))
                }
                onConnStrChange={(value) => setEdit((prev) => (prev ? { ...prev, connStr: value } : prev))}
                onAllowAgentMutationsChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, allowAgentMutations: value } : prev))
                }
                onRequireApprovalChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, requireApprovalForMutations: value } : prev))
                }
                onAllowRedisSetChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, allowRedisSet: value } : prev))
                }
                onAllowRedisExpireChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, allowRedisExpire: value } : prev))
                }
                onAllowRedisDeleteChange={(value) =>
                  setEdit((prev) => (prev ? { ...prev, allowRedisDelete: value } : prev))
                }
                onBrowseFile={() => { void openPicker("edit") }}
                onTest={() => { void testConnectionEdit() }}
                onSubmit={() => { void submitEdit() }}
                onCancel={closeEdit}
                loadDatabases={loadEditDatabases}
                serverKey={editServerKey}
              />
            </div>
          </div>
        ) : null}

        <HostPathPicker
          open={showPicker}
          mode="file"
          title="Select SQLite database file"
          onSelect={(path) => {
            // The manual form takes the path, the raw form takes a connection string.
            if (pickerTarget === "edit") {
              setEdit((prev) =>
                prev
                  ? prev.mode === "manual"
                    ? { ...prev, filePath: path }
                    : { ...prev, connStr: "Data Source=" + path }
                  : prev
              )
            } else {
              setCreate((prev) =>
                prev.mode === "manual"
                  ? { ...prev, filePath: path }
                  : { ...prev, connStr: "Data Source=" + path }
              )
            }
            setShowPicker(false)
          }}
          onClose={() => setShowPicker(false)}
        />

        <DeleteConnectionDialog
          conn={deletingConn}
          onConfirm={() => {
            if (deletingConn) void removeConnection(deletingConn.id)
            setDeletingConn(null)
          }}
          onCancel={() => setDeletingConn(null)}
        />

        <ImportConfirmDialog
          open={showImportConfirm}
          connections={detected.filter((d) => selectedKeys.includes(d.settingsKey))}
          onConfirm={() => { void doImport() }}
          onCancel={() => setShowImportConfirm(false)}
        />

        <DeleteRowConfirmDialog
          open={deleteRowTarget !== null}
          tableName={activeTable?.table ?? ""}
          mutating={mutating}
          onConfirm={() => { void confirmDeleteRow() }}
          onCancel={() => setDeleteRowTarget(null)}
        />

        <ReadOnlyDeleteDialog
          open={showReadOnlyDeleteDialog}
          onClose={() => setShowReadOnlyDeleteDialog(false)}
        />

        <NotificationStack notifications={notifications} onDismiss={dismissNotification} />
      </div>
    </div>
  )
}

