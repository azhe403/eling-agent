import { useRef } from "react"
import { X } from "lucide-react"
import { DbConn, DbTab } from "@/app/dashboard/databases/types"
import { isRedisTab, isRabbitMqVhostTab, isMongoCollectionTab, isSqlQueryTab, tabKey } from "@/app/dashboard/databases/db-tabs"

export interface ExplorerTabBarProps {
  conns: DbConn[]
  openTabs: DbTab[]
  activeTable: DbTab | null
  onActivateTab: (idx: number) => void
  onCloseTab: (idx: number) => void
  onTabContextMenu: (e: React.MouseEvent, idx: number) => void
}

/**
 * The strip of open tables, spanning the top of the explorer.
 *
 * It sits above both the tree and the content, so the tabs never scroll away
 * with the table they opened.
 */
export const ExplorerTabBar = ({
  conns,
  openTabs,
  activeTable,
  onActivateTab,
  onCloseTab,
  onTabContextMenu,
}: ExplorerTabBarProps) => {
  const lastSwitchRef = useRef(0)

  const handleWheel = (event: React.WheelEvent<HTMLDivElement>) => {
    if (Math.abs(event.deltaX) > Math.abs(event.deltaY)) {
      event.currentTarget.scrollLeft += event.deltaX
      event.preventDefault()
      return
    }
    if (openTabs.length < 2 || event.deltaY === 0) return
    const now = Date.now()
    if (now - lastSwitchRef.current < 150) {
      event.preventDefault()
      return
    }
    lastSwitchRef.current = now
    const current = activeTable
      ? openTabs.findIndex((tab) => tabKey(tab) === tabKey(activeTable))
      : -1
    const next = current < 0
      ? 0
      : Math.min(openTabs.length - 1, Math.max(0, current + (event.deltaY > 0 ? 1 : -1)))
    onActivateTab(next)
    event.preventDefault()
  }

  if (openTabs.length === 0) return null

  return (
    <div className="flex shrink-0 items-center gap-1 overflow-x-auto border-b pb-2" onWheel={handleWheel}>
      {openTabs.map((t, idx) => {
        const isActive = activeTable ? tabKey(activeTable) === tabKey(t) : false
        const connName = conns.find((c) => c.id === t.connId)?.name
        const lineTwo = isRedisTab(t)
          ? `db${t.redisDb ?? 0}`
          : isSqlQueryTab(t)
            ? `SQL · ${t.table}`
            : isRabbitMqVhostTab(t)
              ? `vhost ${t.rmqVhost ?? ""}`
              : isMongoCollectionTab(t)
                ? `${t.database ?? ""}.${t.table}`
                : t.table

        return (
          <div
            key={tabKey(t)}
            className={`flex min-w-[208px] cursor-pointer items-center gap-1 rounded border px-2 py-1 text-xs ${
              isActive ? "border-accent bg-accent font-medium" : "border-transparent hover:bg-accent/50"
            }`}
            title={connName ? `${connName} · ${lineTwo}` : lineTwo}
            onClick={() => onActivateTab(idx)}
            onContextMenu={(e) => onTabContextMenu(e, idx)}
          >
            <span className="flex max-w-[160px] flex-col leading-tight">
              <span className="text-[10px] font-normal text-muted-foreground truncate">
                {connName ?? t.connId}
              </span>
              <span className="truncate">{lineTwo}</span>
            </span>
            <button
              className="ml-auto self-center rounded p-1 text-muted-foreground transition-colors hover:bg-foreground/10 hover:text-foreground"
              aria-label={`Close tab ${lineTwo}`}
              onClick={(e) => {
                e.stopPropagation()
                onCloseTab(idx)
              }}
            >
              <X className="size-5" strokeWidth={2.25} />
            </button>
          </div>
        )
      })}
    </div>
  )
}
