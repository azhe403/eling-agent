"use client"

import { useCallback, useEffect, useMemo, useRef, useState } from "react"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { apiFetch } from "@/lib/api"
import { BROWSE_LIMIT_OPTIONS } from "../utils/browse-paging"
import { isSqlQueryTab } from "../db-tabs"
import type { DbConn, DbTab, QueryResult, SchemaInfo } from "../types"
import { MonacoSqlEditor } from "./MonacoSqlEditor"
import type { CompletionContext } from "./completion"
import { withAutoLimit } from "./sql-limit"
import { useSqlFiles, type SqlFileRow } from "./useSqlFiles"

interface QueryTab extends SqlFileRow {
  dirty: boolean
  result: QueryResult | null
  loading: boolean
  error: string | null
  limit: number
  saveStatus: "saved" | "saving" | "retrying"
  /** Which top-level tab's strip this query belongs to. */
  group?: string
}

export interface SqlWorkspaceProps {
  conns: DbConn[]
  connSchemas: Record<string, SchemaInfo>
  dbSchemas: Record<string, SchemaInfo>
  ensureSchema: (id: string) => void
  ensureDbSchema: (id: string, database: string) => void
  /** A table chosen in the explorer tree that should open as a prefilled query. */
  tableRequest?: { table: string; connId: string; database: string | null; nonce: number } | null
  /** The file behind the explorer-level SQL tab that is on screen. */
  activeSqlFileId?: string | null
  /** The top-level explorer tab; SQL sub-tabs are scoped to it. */
  activeTab?: DbTab | null
  /** Creates a standalone query file and opens it as a new top-level tab. */
  onNewStandaloneSql?: () => void
}

const SQL_PROVIDERS = new Set(["Sqlite", "MySql", "PostgreSql"])
const DELETE_SKIP_KEY = "eling.sql.delete.skipUntil"
const DELETE_SKIP_MS = 10 * 60 * 1000
const LAST_TAB_KEY = "eling.sql.lastActiveTab"
const openTabsKey = (topKey: string): string => `eling.sql.openTabs:${topKey}`

const deleteSkipActive = (): boolean => {
  try {
    return Date.now() < Number(window.sessionStorage.getItem(DELETE_SKIP_KEY) ?? 0)
  } catch {
    return false
  }
}

const toTab = (row: SqlFileRow): QueryTab => ({
  ...row,
  dirty: false,
  result: null,
  loading: false,
  error: null,
  limit: 100,
  saveStatus: "saved",
})

/** Table aliases already present in a query, used by JOIN suggestions. */
function aliasesIn(sql: string): Map<string, string> {
  const aliases = new Map<string, string>()
  const pattern = /\b(?:from|join)\s+`?([a-z0-9_]+)`?(?:\s+(?:as\s+)?([a-z0-9_]+))?/gi
  let match: RegExpExecArray | null
  while ((match = pattern.exec(sql)) !== null) {
    if (match[2] && !/^(on|where|join|group|order|limit|left|right|inner|inner join|left join)$/i.test(match[2])) {
      aliases.set(match[1], match[2])
    }
  }
  return aliases
}

export function SqlWorkspace({ conns, connSchemas, dbSchemas, ensureSchema, ensureDbSchema, tableRequest, activeSqlFileId, activeTab, onNewStandaloneSql }: SqlWorkspaceProps) {
  const [tabs, setTabs] = useState<QueryTab[]>([])
  const [activeId, setActiveId] = useState<string | null>(null)
  const [conflicts, setConflicts] = useState<Record<string, SqlFileRow>>({})
  const [renaming, setRenaming] = useState<string | null>(null)
  const [nameDraft, setNameDraft] = useState("")
  const [editorHeight, setEditorHeight] = useState(220)
  const [actionError, setActionError] = useState<string | null>(null)
  const [deleteId, setDeleteId] = useState<string | null>(null)
  const [dontAsk, setDontAsk] = useState(false)
  const resizeRef = useRef<{ y: number; height: number } | null>(null)
  const stripRef = useRef<HTMLDivElement>(null)
  const lastSubSwitchRef = useRef(0)
  const tabsRef = useRef(tabs)
  useEffect(() => { tabsRef.current = tabs }, [tabs])
  const timers = useRef<Record<string, ReturnType<typeof setTimeout>>>({})

  const patchTab = useCallback((id: string, patch: Partial<QueryTab>) => {
    setTabs((prev) => prev.map((tab) => (tab.id === id ? { ...tab, ...patch } : tab)))
  }, [])

  const handleRemote = useCallback((rows: SqlFileRow[]) => {
    const byId = new Map(rows.map((row) => [row.id, row]))
    const local = tabsRef.current
    const byFile = new Map(local.map((tab) => [tab.id, tab]))
    setTabs((prev) => prev.filter((tab) => byId.has(tab.id)).map((tab) => {
      const remote = byId.get(tab.id)!
      if (tab.dirty) return tab
      return { ...tab, sql: remote.sql, name: remote.name, version: remote.version, saveStatus: "saved" }
    }))
    setConflicts((prev) => {
      const next = { ...prev }
      for (const tab of local) {
        const remote = byId.get(tab.id)
        if (!remote) continue
        if (tab.dirty && remote.version !== tab.version) next[tab.id] = remote
        else delete next[tab.id]
      }
      return next
    })
    if (local.length === 0 && rows.length > 0) {
      const first = toTab(rows[0])
      setTabs([first])
      setActiveId(first.id)
    }
    void byFile
  }, [])

  const { files, loaded, error, isConflict, remove } = useSqlFiles(handleRemote)

  useEffect(() => {
    if (!loaded || tabsRef.current.length > 0) return
    if (files.length > 0) {
      const first = toTab(files[0])
      // eslint-disable-next-line react-hooks/set-state-in-effect -- one-shot hydrate of tabs from the loaded SQL file list.
      setTabs([first])
      setActiveId(first.id)
    }
  }, [loaded, files])

  const visibleTabs = useMemo(() => {
    if (activeTab && isSqlQueryTab(activeTab)) {
      const id = activeSqlFileId || tabs.find((tab) => tab.name === activeTab.table)?.id
      return tabs.filter((tab) => tab.id === id || (activeTab.sqlFileId && tab.group === activeTab.sqlFileId))
    }
    if (activeTab) {
      return tabs.filter((tab) =>
        tab.connectionId === activeTab.connId &&
        (tab.database ?? null) === (activeTab.database ?? null) &&
        (tab.source === "table" ||
          (() => {
            const plain = tab.name.replace(/["`\[\]]/g, "")
            return plain === activeTab.table || plain.startsWith(activeTab.table + " ")
          })()),
      )
    }
    return tabs
  }, [tabs, activeTab, activeSqlFileId])
  const active = visibleTabs.find((tab) => tab.id === activeId) ?? visibleTabs[0] ?? null

  const topKey = activeTab
    ? isSqlQueryTab(activeTab)
      ? `sql:${activeTab.table}`
      : `table:${activeTab.connId}:${activeTab.database ?? ""}:${activeTab.table}`
    : ""
  const restoredTopKeys = useRef(new Set<string>())

  // A refresh reopens the set of sub-tabs that was open for this top-level
  // tab, and selects the one that was last active.
  useEffect(() => {
    if (!topKey || !activeTab || restoredTopKeys.current.has(topKey) || files.length === 0) return
    restoredTopKeys.current.add(topKey)

    const belongs = (file: SqlFileRow): boolean => {
      const plain = file.name.replace(/["`\[\]]/g, "")
      if (isSqlQueryTab(activeTab)) return file.id === activeTab.sqlFileId || file.name === activeTab.table
      return file.connectionId === activeTab.connId &&
        (file.database ?? null) === (activeTab.database ?? null) &&
        (plain === activeTab.table || plain.startsWith(activeTab.table + " "))
    }

    let savedIds: string[] = []
    try {
      const raw = window.sessionStorage.getItem(openTabsKey(topKey))
      if (raw) {
        const parsed: unknown = JSON.parse(raw)
        if (Array.isArray(parsed)) savedIds = parsed.filter((id): id is string => typeof id === "string")
      }
    } catch {
      // A bad stored value falls back to the newest matching file.
    }

    let restored = savedIds
      .map((id) => files.find((file) => file.id === id && belongs(file)))
      .filter((file): file is SqlFileRow => Boolean(file))
    if (restored.length === 0) {
      const newest = files.filter(belongs).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt))[0]
      restored = newest ? [newest] : []
    }
    if (restored.length === 0) return

    setTabs((prev) => {
      const known = new Set(prev.map((tab) => tab.id))
      return [...prev, ...restored.filter((file) => !known.has(file.id)).map(toTab)]
    })

    let lastId = restored[restored.length - 1].id
    try {
      const raw = window.sessionStorage.getItem(LAST_TAB_KEY)
      if (raw) {
        const saved: unknown = JSON.parse(raw)
        if (
          saved && typeof saved === "object" &&
          (saved as { topKey?: unknown }).topKey === topKey &&
          restored.some((file) => file.id === (saved as { id?: unknown }).id)
        ) {
          lastId = (saved as { id: string }).id
        }
      }
    } catch {
      // Keep the last restored tab as the active one.
    }
    setActiveId(lastId)
  }, [topKey, files, activeTab])

  useEffect(() => {
    if (!topKey || !restoredTopKeys.current.has(topKey)) return
    try {
      window.sessionStorage.setItem(openTabsKey(topKey), JSON.stringify(visibleTabs.map((tab) => tab.id)))
      if (active?.id) {
        window.sessionStorage.setItem(LAST_TAB_KEY, JSON.stringify({ topKey, id: active.id }))
      }
    } catch {
      // Private browsing simply loses the remembered tab set.
    }
  }, [topKey, visibleTabs, active?.id])

  // Completion reads the schema from the shared cache; a standalone query tab
  // has no expanded tree item to trigger a load, so ask for it here.
  useEffect(() => {
    if (!active?.connectionId) return
    if (active.database) ensureDbSchema(active.connectionId, active.database)
    else ensureSchema(active.connectionId)
  }, [active?.connectionId, active?.database, ensureSchema, ensureDbSchema])

  const sqlConns = useMemo(() => conns.filter((conn) => SQL_PROVIDERS.has(conn.provider)), [conns])
  const activeSchema = active?.database
    ? dbSchemas[`${active.connectionId}:${active.database}`]
    : active?.connectionId
      ? connSchemas[active.connectionId]
      : null

  const save = useCallback(async (tab: QueryTab) => {
    patchTab(tab.id, { saveStatus: "saving" })
    try {
      const saved = await apiFetch<SqlFileRow>("/api/db/sql-files/" + encodeURIComponent(tab.id), {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          name: tab.name,
          sql: tab.sql,
          connectionId: tab.connectionId,
          database: tab.database,
          expectedVersion: tab.version,
        }),
      })
      setTabs((prev) => prev.map((item) => (item.id === tab.id
        ? { ...item, version: saved.version, dirty: false, saveStatus: "saved" }
        : item)))
      setConflicts((prev) => {
        const next = { ...prev }
        delete next[tab.id]
        return next
      })
    } catch (e) {
      patchTab(tab.id, { saveStatus: "retrying" })
      if (isConflict(e)) {
        const rows = await apiFetch<SqlFileRow[]>("/api/db/sql-files").catch(() => [] as SqlFileRow[])
        const remote = rows.find((row) => row.id === tab.id)
        if (remote) setConflicts((prev) => ({ ...prev, [tab.id]: remote }))
      }
    }
  }, [isConflict, patchTab])

  const queueSave = useCallback((tab: QueryTab) => {
    if (timers.current[tab.id]) clearTimeout(timers.current[tab.id])
    patchTab(tab.id, { dirty: true })
    timers.current[tab.id] = setTimeout(() => {
      const current = tabsRef.current.find((item) => item.id === tab.id)
      if (current) void save(current)
    }, 800)
  }, [patchTab, save])

  const changeSql = useCallback((value: string) => {
    if (!active) return
    patchTab(active.id, { sql: value })
    const next = { ...active, sql: value }
    queueSave(next)
  }, [active, patchTab, queueSave])

  const changeConnection = useCallback((value: string | null) => {
    if (!active) return
    const connectionId = value || null
    patchTab(active.id, { connectionId })
    if (connectionId) ensureSchema(connectionId)
    const next = { ...active, connectionId }
    queueSave(next)
  }, [active, ensureSchema, patchTab, queueSave])

  const changeDatabase = useCallback((value: string | null) => {
    if (!active) return
    const database = value || null
    patchTab(active.id, { database })
    if (active.connectionId && database) ensureDbSchema(active.connectionId, database)
    queueSave({ ...active, database })
  }, [active, ensureDbSchema, patchTab, queueSave])

  const changeLimit = useCallback((value: string | null) => {
    if (!active) return
    const limit = Number(value ?? 100)
    patchTab(active.id, { limit: Number.isFinite(limit) ? limit : 100 })
  }, [active, patchTab])

  const run = useCallback(async () => {
    const tab = tabsRef.current.find((item) => item.id === active?.id)
    if (!tab || !tab.connectionId) return
    patchTab(tab.id, { loading: true, error: null })
    try {
      const trimmed = tab.sql.trim()
      if (/^\s*(insert|update|delete|create|alter|drop|truncate|replace)\b/i.test(trimmed)) {
        const data = await apiFetch<{ affectedRows: number; truncated: boolean }>(
          `/api/databases/${encodeURIComponent(tab.connectionId)}/mutate`,
          {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ sql: trimmed, maxAffectedRows: 1000, database: tab.database }),
          },
        )
        patchTab(tab.id, {
          result: { columns: ["affectedRows", "truncated"], rows: [[data.affectedRows, data.truncated]], truncated: false },
        })
      } else {
        const finalSql = withAutoLimit(tab.sql, tab.limit)
        const result = await apiFetch<QueryResult>(
          `/api/databases/${encodeURIComponent(tab.connectionId)}/query`,
          {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ sql: finalSql, maxRows: tab.limit, database: tab.database }),
          },
        )
        patchTab(tab.id, { result })
      }
    } catch (e) {
      patchTab(tab.id, { error: e instanceof Error ? e.message : "query failed" })
    } finally {
      patchTab(tab.id, { loading: false })
    }
  }, [active?.id, patchTab])

  const openFromTable = useCallback(async (table: string, connId: string, database: string | null) => {
    try {
      let name = table
      let suffix = 2
      while (tabsRef.current.some((t) => t.name === name && t.connectionId === connId)) {
        name = `${table} ${suffix++}`
      }
      const created = await apiFetch<SqlFileRow>("/api/db/sql-files", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          name,
          sql: `SELECT * FROM ${table}`,
          connectionId: connId,
          database,
          expectedVersion: null,
          source: "table",
        }),
      })
      const tab = toTab(created)
      setTabs((prev) => [...prev, tab])
      setActiveId(tab.id)
      setActionError(null)
    } catch (e) {
      setActionError(e instanceof Error ? e.message : "could not create SQL query")
    }
  }, [])

  const lastTableNonce = useRef<number | null>(null)
  useEffect(() => {
    if (!tableRequest || lastTableNonce.current === tableRequest.nonce) return
    lastTableNonce.current = tableRequest.nonce
    const provider = conns.find((conn) => conn.id === tableRequest.connId)?.provider
    const quote = provider === "MySql" ? "`" : '"'
    void openFromTable(`${quote}${tableRequest.table}${quote}`, tableRequest.connId, tableRequest.database)
  }, [tableRequest, conns, openFromTable])

  const newSubQuery = useCallback(async () => {
    try {
      const created = await apiFetch<SqlFileRow>("/api/db/sql-files", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          name: "",
          sql: "SELECT 1",
          connectionId: activeTab?.connId ?? null,
          database: activeTab?.database ?? null,
          expectedVersion: null,
          source: "new",
        }),
      })
      const tab: QueryTab = { ...toTab(created), group: activeTab?.sqlFileId ?? created.id }
      setTabs((prev) => [...prev, tab])
      setActiveId(tab.id)
      setActionError(null)
    } catch (e) {
      setActionError(e instanceof Error ? e.message : "could not create SQL query")
    }
  }, [activeTab])

  useEffect(() => {
    if (!activeTab || !isSqlQueryTab(activeTab)) return
    const row = activeSqlFileId
      ? files.find((file) => file.id === activeSqlFileId)
      : files.find((file) => file.name === activeTab.table)
    if (!row) return
    // eslint-disable-next-line react-hooks/set-state-in-effect -- open the SQL file requested by the active tab.
    setTabs((prev) => (prev.some((tab) => tab.id === row.id) ? prev : [...prev, toTab(row)]))
    setActiveId(row.id)
  }, [activeTab, activeSqlFileId, files])

  const performDelete = useCallback(async (id: string) => {
    if (timers.current[id]) clearTimeout(timers.current[id])
    try {
      await remove(id)
      setTabs((prev) => {
        const next = prev.filter((tab) => tab.id !== id)
        setActiveId((current) => (current === id ? (next[0]?.id ?? null) : current))
        return next
      })
    } catch (e) {
      setActionError(e instanceof Error ? e.message : "could not delete SQL file")
    }
  }, [remove])

  const requestDelete = useCallback((id: string) => {
    if (deleteSkipActive()) {
      void performDelete(id)
      return
    }
    setDontAsk(false)
    setDeleteId(id)
  }, [performDelete])

  const confirmDelete = useCallback(() => {
    const id = deleteId
    if (!id) return
    if (dontAsk) {
      try {
        window.sessionStorage.setItem(DELETE_SKIP_KEY, String(Date.now() + DELETE_SKIP_MS))
      } catch {
        // Private browsing still gets the normal dialog next time.
      }
    }
    setDeleteId(null)
    void performDelete(id)
  }, [deleteId, dontAsk, performDelete])

  const commitRename = useCallback(async (id: string) => {
    const tab = tabsRef.current.find((item) => item.id === id)
    if (!tab || !nameDraft.trim()) {
      setRenaming(null)
      return
    }
    patchTab(id, { name: nameDraft.trim() })
    setRenaming(null)
    await save({ ...tab, name: nameDraft.trim(), dirty: true })
  }, [nameDraft, patchTab, save])

  const applyRemote = useCallback(async (id: string) => {
    const remote = conflicts[id]
    const tab = tabsRef.current.find((item) => item.id === id)
    if (!remote || !tab) return
    patchTab(id, { sql: remote.sql, name: remote.name, version: remote.version, dirty: false, saveStatus: "saved" })
    setConflicts((prev) => {
      const next = { ...prev }
      delete next[id]
      return next
    })
  }, [conflicts, patchTab])

  const keepMine = useCallback(async (id: string) => {
    const remote = conflicts[id]
    const tab = tabsRef.current.find((item) => item.id === id)
    if (!remote || !tab) return
    await save({ ...tab, version: remote.version, dirty: true })
  }, [conflicts, save])

  const getContext = useCallback((): CompletionContext => {
    const tab = tabsRef.current.find((item) => item.id === active?.id)
    return {
      schema: activeSchema ?? null,
      lastColumns: tab?.result?.columns ?? [],
      aliases: aliasesIn(tab?.sql ?? ""),
      connectionId: tab?.connectionId ?? active?.connectionId ?? null,
      database: tab?.database ?? null,
    }
  }, [active?.id, active?.connectionId, activeSchema])

  if (!loaded) return <p className="p-3 text-sm text-muted-foreground">Loading SQL files…</p>

  return (
    <div className="flex h-full min-h-0 flex-col gap-2">
      {!activeTab || !isSqlQueryTab(activeTab) ? (
      <div className="flex shrink-0 items-center gap-2">
        <div
          ref={stripRef}
          className="flex min-w-0 flex-1 items-center gap-2 overflow-x-auto px-1 py-0.5"
          onWheel={(e) => {
            const strip = stripRef.current
            if (!strip) return
            if (Math.abs(e.deltaX) > Math.abs(e.deltaY)) {
              strip.scrollLeft += e.deltaX
              e.preventDefault()
              return
            }
            if (visibleTabs.length < 2 || e.deltaY === 0) return
            const now = Date.now()
            if (now - lastSubSwitchRef.current < 150) {
              e.preventDefault()
              return
            }
            lastSubSwitchRef.current = now
            const current = visibleTabs.findIndex((tab) => tab.id === active?.id)
            const next = current < 0
              ? 0
              : Math.min(visibleTabs.length - 1, Math.max(0, current + (e.deltaY > 0 ? 1 : -1)))
            setActiveId(visibleTabs[next].id)
            e.preventDefault()
          }}
        >
          {visibleTabs.map((tab) => {
            const isActive = tab.id === active?.id
            return (
              <div
                key={tab.id}
                className={`flex shrink-0 items-center gap-2 whitespace-nowrap rounded border px-2.5 py-1.5 text-xs transition-colors ${
                  isActive ? "border-accent bg-accent font-medium" : "bg-muted/40 hover:bg-accent/40"
                }`}
              >
                {renaming === tab.id ? (
                  <Input
                    autoFocus
                    className="h-6 w-36 text-xs"
                    value={nameDraft}
                    onChange={(e) => setNameDraft(e.target.value)}
                    onBlur={() => void commitRename(tab.id)}
                    onKeyDown={(e) => { if (e.key === "Enter") void commitRename(tab.id) }}
                  />
                ) : (
                  <button
                    type="button"
                    title={tab.name}
                    className="cursor-pointer"
                    onDoubleClick={() => { setRenaming(tab.id); setNameDraft(tab.name) }}
                    onClick={() => setActiveId(tab.id)}
                  >
                    {tab.name}
                  </button>
                )}
                <button
                  type="button"
                  aria-label={`Delete ${tab.name}`}
                  className="cursor-pointer rounded px-1 text-muted-foreground transition-colors hover:bg-foreground/10 hover:text-foreground"
                  onClick={() => requestDelete(tab.id)}
                >
                  ×
                </button>
              </div>
            )
          })}
        </div>
        <Button
          size="sm"
          variant="outline"
          onClick={() => {
            if (activeTab && !isSqlQueryTab(activeTab)) {
              const provider = conns.find((conn) => conn.id === activeTab.connId)?.provider
              const quote = provider === "MySql" ? "`" : '"'
              void openFromTable(`${quote}${activeTab.table}${quote}`, activeTab.connId, activeTab.database ?? null)
              return
            }
            void newSubQuery()
          }}
        >
          New SQL query
        </Button>
      </div>
      ) : null}

      {error || actionError ? <p className="text-xs text-destructive">{actionError ?? error}</p> : null}

      {active ? (
        <>
          <div className="flex shrink-0 flex-wrap items-center gap-2">
            <Select value={active.connectionId ?? ""} onValueChange={changeConnection}>
              <SelectTrigger className="h-8 w-44 text-xs">
                <SelectValue>{conns.find((conn) => conn.id === active.connectionId)?.name ?? "connection"}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                {sqlConns.map((conn) => <SelectItem key={conn.id} value={conn.id}>{conn.name}</SelectItem>)}
              </SelectContent>
            </Select>
            {active.source === "table" ? (
              <Badge variant="outline" className="text-[10px]">db: {active.database ?? "default"}</Badge>
            ) : (
              <Select value={active.database ?? "__all__"} onValueChange={(v) => changeDatabase(v === "__all__" ? "" : v)}>
                <SelectTrigger className="h-8 w-44 text-xs">
                  <SelectValue>{active.database ?? "(default database)"}</SelectValue>
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="__all__">(default database)</SelectItem>
                  {(activeSchema?.databases ?? []).map((db) => <SelectItem key={db} value={db}>{db}</SelectItem>)}
                </SelectContent>
              </Select>
            )}
            <Select value={String(active.limit)} onValueChange={changeLimit}>
              <SelectTrigger className="h-8 w-28 text-xs"><SelectValue>{active.limit}</SelectValue></SelectTrigger>
              <SelectContent>
                {BROWSE_LIMIT_OPTIONS.map((n) => <SelectItem key={n} value={String(n)}>{n}</SelectItem>)}
              </SelectContent>
            </Select>
            <Badge variant="outline" className="text-[10px]">auto-LIMIT {active.limit}</Badge>
            <Badge variant="outline" className="text-[10px]">{active.saveStatus}</Badge>
            <Button size="sm" onClick={() => void run()} disabled={active.loading || !active.connectionId}>
              {active.loading ? "Running…" : "Run"}
            </Button>
            <span className="text-[10px] text-muted-foreground">Ctrl+Enter</span>
          </div>

          {conflicts[active.id] ? (
            <div className="flex shrink-0 items-center gap-2 rounded border border-orange-500/40 bg-orange-500/10 p-2 text-xs">
              <span>File changed in another browser.</span>
              <Button size="sm" variant="outline" onClick={() => void applyRemote(active.id)}>Load remote</Button>
              <Button size="sm" variant="outline" onClick={() => void keepMine(active.id)}>Keep mine</Button>
            </div>
          ) : null}

          <div className="flex min-h-0 flex-1 flex-col">
            <div
              style={active.result ? { height: editorHeight } : undefined}
              className={active.result ? "min-h-32 shrink-0 overflow-hidden rounded border" : "min-h-40 flex-1 overflow-hidden rounded border"}
            >
              <MonacoSqlEditor value={active.sql} onChange={changeSql} onRun={() => void run()} getContext={getContext} />
            </div>

            {active.result ? (
              <>
                <div
                  role="separator"
                  aria-orientation="horizontal"
                  aria-label="Resize SQL editor and result grid"
                  title="Drag to resize editor and results"
                  className="mx-1 my-1 h-1.5 shrink-0 cursor-row-resize rounded bg-border hover:bg-accent"
                  onPointerDown={(e) => {
                    resizeRef.current = { y: e.clientY, height: editorHeight }
                    e.currentTarget.setPointerCapture(e.pointerId)
                  }}
                  onPointerMove={(e) => {
                    const drag = resizeRef.current
                    if (!drag) return
                    setEditorHeight(Math.max(120, Math.min(drag.height + e.clientY - drag.y, 700)))
                  }}
                  onPointerUp={() => { resizeRef.current = null }}
                  onPointerCancel={() => { resizeRef.current = null }}
                />
                <div className="min-h-0 flex-1 overflow-auto rounded border">
                  <table className="w-full text-xs">
                    <thead className="sticky top-0 bg-muted/60"><tr>
                      {active.result.columns.map((column) => <th key={column} className="border-b px-2 py-1 text-left">{column}</th>)}
                    </tr></thead>
                    <tbody>
                      {active.result.rows.map((row, i) => <tr key={i}>
                        {row.map((value, j) => <td key={j} className="border-b px-2 py-1 whitespace-nowrap">{String(value ?? "")}</td>)}
                      </tr>)}
                    </tbody>
                  </table>
                  {active.result.truncated ? <p className="p-1 text-[10px] text-muted-foreground">Truncated.</p> : null}
                </div>
              </>
            ) : null}
          </div>

          {active.error ? <p className="shrink-0 text-xs text-destructive">{active.error}</p> : null}
        </>
      ) : (
        <p className="text-sm text-muted-foreground">No SQL file open. Use New SQL query to create one.</p>
      )}

      <AlertDialog open={deleteId !== null} onOpenChange={(open) => { if (!open) setDeleteId(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete SQL file?</AlertDialogTitle>
            <AlertDialogDescription>This cannot be undone.</AlertDialogDescription>
          </AlertDialogHeader>
          <label className="flex cursor-pointer items-center gap-2 text-xs">
            <Checkbox
              className="cursor-pointer"
              checked={dontAsk}
              onCheckedChange={(checked) => setDontAsk(checked === true)}
              aria-label="Don't ask for 10 minutes"
            />
            Don&apos;t ask for 10 minutes
          </label>
          <AlertDialogFooter>
            <AlertDialogCancel onClick={() => setDeleteId(null)}>Cancel</AlertDialogCancel>
            <AlertDialogAction variant="destructive" onClick={confirmDelete}>Delete</AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  )
}
