"use client"

import { useMemo, useState } from "react"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { Input } from "@/components/ui/input"
import type { RabbitMqExchange, RabbitMqQueue } from "@/app/dashboard/databases/types"
import {
  RMQ_DEFAULT_EXCHANGE_LABEL,
  RMQ_LIST_PAGE,
  buildRmqTree,
  filterRmqByName,
  flattenRmqTree,
  sortRmqByName,
} from "@/app/dashboard/databases/rabbitmq-browser"
import { RabbitMqQueuePanel } from "./RabbitMqQueuePanel"
import { RabbitMqExchangePanel } from "./RabbitMqExchangePanel"
import type { RmqSectionView, RmqVhostView } from "@/app/dashboard/databases/rabbitmq-view"
import { rmqSectionView, updateRmqSection } from "@/app/dashboard/databases/rabbitmq-view"
import { useMediaQuery } from "@/hooks/use-media-query"
import { XL_BREAKPOINT } from "@/lib/constants"
import {
  RMQ_SPLITTER_PX,
  RMQ_TREE_WIDTH,
  RmqSplitter,
  clampRmqTreeWidth,
  readRmqTreeWidth,
  writeRmqTreeWidth,
} from "./RmqSplitter"

export interface RabbitMqVhostPanelProps {
  connId: string
  connName: string
  vhost: string
  /** Undefined while the vhost's queues are still loading. */
  queues: RabbitMqQueue[] | undefined
  exchanges: RabbitMqExchange[]
  /** True when the connection grants publish and is not read-only. */
  publishAllowed: boolean
  /** The sub-tab, search, groups, paging and pick of this vhost, kept by the page per tab. */
  view: RmqVhostView
  onViewChange: (view: RmqVhostView) => void
}

/**
 * One vhost: its exchanges and queues as two sub-tabs, each a name tree split
 * on dots. Names with a search query are shown with their groups open. Picking
 * a leaf opens its detail beside the tree (stacked below it on narrow
 * screens). Only the first page of rows is drawn; "Show more" adds the next.
 */
export function RabbitMqVhostPanel({
  connId,
  connName,
  vhost,
  queues,
  exchanges,
  publishAllowed,
  view,
  onViewChange,
}: RabbitMqVhostPanelProps) {
  const section = view.section
  const current: RmqSectionView = rmqSectionView(view, section)
  const { query, limit, selected } = current
  const openGroups = current.expanded

  const patch = (next: Partial<RmqSectionView>) => onViewChange(updateRmqSection(view, section, next))
  const isWide = useMediaQuery(`(min-width: ${XL_BREAKPOINT}px)`)
  const [treeWidth, setTreeWidth] = useState<number>(() => readRmqTreeWidth() ?? RMQ_TREE_WIDTH.initial)

  const sortedQueues = useMemo(() => sortRmqByName(queues ?? []), [queues])
  const sortedExchanges = useMemo(() => sortRmqByName(exchanges), [exchanges])
  const rows: Array<RabbitMqQueue | RabbitMqExchange> = section === "queues" ? sortedQueues : sortedExchanges
  const searching = query.trim() !== ""
  const matches = useMemo(() => filterRmqByName(rows, query), [rows, query])
  const tree = useMemo(() => buildRmqTree(matches), [matches])
  const flat = useMemo(
    () => flattenRmqTree(tree, (prefix) => searching || openGroups.includes(prefix)),
    [tree, searching, openGroups],
  )
  const shown = flat.slice(0, limit)
  const remaining = flat.length - shown.length

  // Each sub-tab keeps its own search, open groups, paging and pick.
  const choose = (next: RmqVhostView["section"]) => onViewChange({ ...view, section: next })
  const search = (value: string) => patch({ query: value, limit: RMQ_LIST_PAGE })
  const toggle = (prefix: string) =>
    patch({
      expanded: openGroups.includes(prefix)
        ? openGroups.filter((open) => open !== prefix)
        : [...openGroups, prefix],
    })

  const noun = section === "queues" ? "queues" : "exchanges"
  const status =
    section === "queues" && queues === undefined
      ? "Loading queues."
      : matches.length === 0
        ? searching ? `No ${noun} match “${query.trim()}”.` : `No ${noun} in this vhost.`
        : `Showing ${matches.length}${searching ? " matching" : ""} ${noun}.`

  const selectedQueue = section === "queues" && selected !== null ? sortedQueues.find((q) => q.name === selected) : undefined
  const selectedExchange =
    section === "exchanges" && selected !== null ? sortedExchanges.find((x) => x.name === selected) : undefined
  const detail = selectedQueue ? (
    <RabbitMqQueuePanel
      key={`q:${selectedQueue.name}`}
      connId={connId}
      connName={connName}
      vhost={vhost}
      queue={selectedQueue.name}
      publishAllowed={publishAllowed}
      exchanges={exchanges}
    />
  ) : selectedExchange ? (
    <RabbitMqExchangePanel
      key={`x:${selectedExchange.name}`}
      connId={connId}
      connName={connName}
      vhost={vhost}
      exchange={selectedExchange.name}
      info={selectedExchange}
      publishAllowed={publishAllowed}
      exchanges={exchanges}
    />
  ) : null

  // The tree and detail sit side by side only on wide screens; narrow ones stack, with no divider.
  const split = isWide && detail !== null

  return (
    <div className="flex h-full min-h-0 flex-col gap-3 overflow-auto p-3 text-sm">
      <header className="flex flex-wrap items-center gap-2">
        <span className="font-medium">vhost {vhost}</span>
        <Badge variant="outline">{connName}</Badge>
      </header>

      <Tabs value={section} onValueChange={(next) => choose(next as RmqVhostView["section"])}>
        <TabsList aria-label="Vhost contents">
          <TabsTrigger value="exchanges">{`Exchanges (${exchanges.length})`}</TabsTrigger>
          <TabsTrigger value="queues">{queues === undefined ? "Queues" : `Queues (${queues.length})`}</TabsTrigger>
        </TabsList>
      </Tabs>

      <Input
        placeholder={section === "queues" ? "Search queues" : "Search exchanges"}
        aria-label={section === "queues" ? "Search queues" : "Search exchanges"}
        value={query}
        onChange={(e) => search(e.target.value)}
      />
      <p role="status" className="text-xs text-muted-foreground">{status}</p>

      <div
        className={`grid min-h-0 flex-1 ${split ? "gap-0" : "gap-2"}`}
        style={split ? { gridTemplateColumns: `${treeWidth}px ${RMQ_SPLITTER_PX}px minmax(${RMQ_TREE_WIDTH.minDetail}px, 1fr)` } : undefined}
      >
        <div className="flex max-h-[45vh] min-h-0 min-w-0 flex-col overflow-hidden rounded-md border p-2 xl:max-h-none">
          <div className="min-h-0 flex-1 overflow-auto">
            <ul aria-label={section === "queues" ? "Queues" : "Exchanges"} className="space-y-0.5">
              {shown.map((row) => {
                if (row.kind === "folder") {
                  return (
                    <li key={row.key}>
                      <button
                        type="button"
                        aria-expanded={row.open}
                        disabled={searching}
                        title={row.prefix}
                        onClick={() => toggle(row.prefix)}
                        style={{ paddingLeft: row.depth * 12 + 4 }}
                        className="flex w-full items-center gap-1 rounded py-0.5 pr-1 text-left text-xs font-medium text-muted-foreground hover:bg-accent hover:text-foreground disabled:hover:bg-transparent"
                      >
                        <span aria-hidden="true">{row.open ? "▾" : "▸"}</span>
                        <span className="min-w-0 flex-1 truncate">📁 {row.segment}</span>
                        <span className="shrink-0 tabular-nums">{row.count}</span>
                      </button>
                    </li>
                  )
                }
                const name = row.item.name
                const isSelected = selected === name
                const leafClass = `flex w-full items-center gap-2 rounded py-0.5 pr-1 text-left text-xs hover:bg-accent ${isSelected ? "bg-accent font-medium" : ""}`
                if (section === "queues") {
                  const queue = row.item as RabbitMqQueue
                  return (
                    <li key={row.key}>
                      <button
                        type="button"
                        aria-pressed={isSelected}
                        title={name}
                        onClick={() => patch({ selected: name })}
                        style={{ paddingLeft: row.depth * 12 + 4 }}
                        className={leafClass}
                      >
                        <span aria-hidden="true">📨</span>
                        <span className="min-w-0 flex-1 truncate">{row.segment}</span>
                        <span className="shrink-0 tabular-nums text-muted-foreground">ready {queue.messagesReady}</span>
                        <span className="shrink-0 tabular-nums text-muted-foreground">unacked {queue.messagesUnacknowledged}</span>
                        <span className="shrink-0 tabular-nums text-muted-foreground">consumers {queue.consumers}</span>
                      </button>
                    </li>
                  )
                }
                const exchange = row.item as RabbitMqExchange
                return (
                  <li key={row.key}>
                    <button
                      type="button"
                      aria-pressed={isSelected}
                      title={name === "" ? RMQ_DEFAULT_EXCHANGE_LABEL : name}
                      onClick={() => patch({ selected: name })}
                      style={{ paddingLeft: row.depth * 12 + 4 }}
                      className={leafClass}
                    >
                      <span aria-hidden="true">⇄</span>
                      <span className="min-w-0 flex-1 truncate">{name === "" ? RMQ_DEFAULT_EXCHANGE_LABEL : row.segment}</span>
                      <span className="shrink-0 text-muted-foreground">{exchange.type}</span>
                    </button>
                  </li>
                )
              })}
            </ul>
            {remaining > 0 ? (
              <Button
                size="sm"
                variant="outline"
                className="mt-2 w-fit"
                onClick={() => patch({ limit: limit + RMQ_LIST_PAGE })}
              >
                Show {Math.min(RMQ_LIST_PAGE, remaining)} more rows ({remaining} left)
              </Button>
            ) : null}
          </div>
        </div>

        {split ? (
          <RmqSplitter
            width={treeWidth}
            onResize={(next) => setTreeWidth(clampRmqTreeWidth(next))}
            onCommit={(next) => writeRmqTreeWidth(clampRmqTreeWidth(next))}
            onReset={() => {
              setTreeWidth(RMQ_TREE_WIDTH.initial)
              writeRmqTreeWidth(null)
            }}
          />
        ) : null}
        {detail ? (
          <div className="flex min-h-[16rem] min-w-0 flex-col overflow-hidden rounded-md border">

            <div className="flex shrink-0 justify-end p-1">
              <Button size="sm" variant="ghost" aria-label="Close detail" onClick={() => patch({ selected: null })}>

                Close
              </Button>
            </div>
            <div className="min-h-0 flex-1 overflow-auto">{detail}</div>
          </div>
        ) : null}
      </div>
    </div>
  )
}
