"use client"

import { useMemo, useState } from "react"
import { useRouter } from "next/navigation"
import { CheckCheck, Trash2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Switch } from "@/components/ui/switch"
import { relativeTime } from "@/lib/date-utils"

import { useNotifications } from "./notification-provider"
import { CATEGORY_LABELS, categoryOf, type NotificationCategory } from "./notification-categories"
import type { NotificationLevel } from "./notification-types"

const LEVEL_DOT: Record<NotificationLevel, string> = {
  info: "bg-sky-500",
  success: "bg-emerald-500",
  warning: "bg-amber-500",
  error: "bg-destructive",
}

type Filter = "all" | "attention" | NotificationCategory

/** The feed list with its filters, read controls and the per-channel opt-ins. */
export function NotificationPanel() {
  const {
    notifications,
    unread,
    displayEnabled,
    setDisplayEnabled,
    markRead,
    markAllRead,
    clear,
    pushEnabled,
    pushBusy,
    pushStatus,
    setPushEnabled,
    sendTestPush,
  } = useNotifications()
  const [filter, setFilter] = useState<Filter>("all")
  const router = useRouter()

  const visible = useMemo(
    () =>
      filter === "attention"
        ? notifications.filter((entry) => entry.level === "warning" || entry.level === "error")
        : filter === "all"
          ? notifications
          : notifications.filter((entry) => categoryOf(entry) === filter),
    [notifications, filter]
  )

  // Only the categories the feed actually carries get a chip, so the row never
  // grows empty filters.
  const categories = useMemo(() => {
    const present = new Set(notifications.map(categoryOf))
    return (Object.keys(CATEGORY_LABELS) as NotificationCategory[]).filter((category) =>
      present.has(category)
    )
  }, [notifications])

  const open = (id: string, link: string | null, readAt: string | null) => {
    if (!readAt) markRead([id])
    if (link) router.push(link)
  }

  const chip = (value: Filter, label: string) => (
    <button
      key={value}
      type="button"
      aria-pressed={filter === value}
      onClick={() => setFilter(value)}
      className={
        filter === value
          ? "rounded-md bg-background px-2 py-0.5 text-xs font-medium text-foreground shadow-sm"
          : "rounded-md px-2 py-0.5 text-xs font-medium text-muted-foreground hover:text-foreground"
      }
    >
      {label}
    </button>
  )

  return (
    <div className="flex flex-col">
      <div className="flex items-center justify-between gap-2 border-b px-3 py-2">
        <span className="text-sm font-medium">Notifications</span>
        <div className="flex items-center gap-1">
          <Button
            variant="ghost"
            size="icon"
            className="size-7"
            aria-label="Mark all read"
            onClick={markAllRead}
            disabled={unread === 0}
          >
            <CheckCheck className="size-4" />
          </Button>
          <Button
            variant="ghost"
            size="icon"
            className="size-7"
            aria-label="Clear all"
            onClick={clear}
            disabled={notifications.length === 0}
          >
            <Trash2 className="size-4" />
          </Button>
        </div>
      </div>

      <div className="flex items-center gap-1 rounded-lg border-b bg-muted/40 px-3 py-1.5">
        {chip("all", "All")}
        {chip("attention", "Needs attention")}
        {categories.map((category) => chip(category, CATEGORY_LABELS[category]))}
      </div>

      <div className="max-h-80 overflow-y-auto">
        {visible.length === 0 ? (
          <p className="px-3 py-6 text-center text-xs text-muted-foreground">Nothing here yet.</p>
        ) : (
          visible.map((entry) => (
            <button
              key={entry.id}
              type="button"
              onClick={() => open(entry.id, entry.link, entry.readAt)}
              className="flex w-full items-start gap-2 border-b px-3 py-2 text-left last:border-b-0 hover:bg-muted/60"
            >
              <span className={`mt-1.5 size-2 shrink-0 rounded-full ${LEVEL_DOT[entry.level] ?? "bg-muted-foreground"}`} />
              <span className="min-w-0 flex-1">
                <span className={`block text-sm ${entry.readAt ? "text-muted-foreground" : "font-medium"}`}>
                  {entry.title}
                </span>
                <span className="block truncate text-xs text-muted-foreground">{entry.message}</span>
                <span className="mt-0.5 block text-[10px] uppercase tracking-wide text-muted-foreground/70">
                  {entry.source} · {relativeTime(entry.createdAt)}
                </span>
              </span>
            </button>
          ))
        )}
      </div>

      <div className="border-t px-3 py-2">
        <label htmlFor="notifications-enabled" className="flex items-center gap-2 text-xs text-muted-foreground">
          <Switch
            id="notifications-enabled"
            checked={displayEnabled}
            onCheckedChange={(checked) => setDisplayEnabled(Boolean(checked))}
          />
          Enable notifications
        </label>
      </div>

      <div className="border-t px-3 py-2">
        <div className="flex items-center justify-between gap-3">
          <label htmlFor="browser-push-enabled" className="flex min-w-0 items-center gap-2 text-xs text-muted-foreground">
            <Switch
              id="browser-push-enabled"
              checked={pushEnabled}
              disabled={pushBusy}
              onCheckedChange={(checked) => setPushEnabled(Boolean(checked))}
            />
            Browser push (works while the dashboard is closed)
          </label>
          <Button
            variant="outline"
            size="sm"
            className="h-7 shrink-0 text-[11px]"
            disabled={pushBusy || !pushEnabled}
            onClick={sendTestPush}
          >
            Send test push
          </Button>
        </div>
        {pushStatus ? <p className="mt-1 text-xs text-muted-foreground">{pushStatus}</p> : null}
      </div>
    </div>
  )
}
