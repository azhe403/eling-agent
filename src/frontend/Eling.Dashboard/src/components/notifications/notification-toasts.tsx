"use client"

import { useEffect } from "react"
import { AlertCircle, CheckCircle2, Info, TriangleAlert, X } from "lucide-react"

import type { ElingNotification } from "./notification-types"

const TOAST_TTL_MS = 4000

/**
 * The transient half of the feed: toasts stack bottom-right and dismiss
 * themselves, so a reader who looks away does not come back to a wall.
 */
export function NotificationToasts({
  toasts,
  onDismiss,
}: {
  toasts: ElingNotification[]
  onDismiss: (id: string) => void
}) {
  if (toasts.length === 0) return null
  return (
    <div className="pointer-events-none fixed bottom-4 right-4 z-[100] flex w-80 max-w-[calc(100vw-2rem)] flex-col gap-2">
      {toasts.map((toast) => (
        <Toast key={toast.id} notification={toast} onDismiss={onDismiss} />
      ))}
    </div>
  )
}

function Toast({ notification, onDismiss }: { notification: ElingNotification; onDismiss: (id: string) => void }) {
  useEffect(() => {
    const timer = setTimeout(() => onDismiss(notification.id), TOAST_TTL_MS)
    return () => clearTimeout(timer)
  }, [notification.id, onDismiss])

  const Icon =
    notification.level === "error"
      ? AlertCircle
      : notification.level === "warning"
        ? TriangleAlert
        : notification.level === "success"
          ? CheckCircle2
          : Info

  return (
    <div
      role="status"
      className="pointer-events-auto flex items-start gap-2.5 rounded-lg border bg-background p-3 shadow-lg animate-in fade-in-0 slide-in-from-right-8 duration-300"
    >
      <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-full bg-muted text-muted-foreground">
        <Icon className="size-3.5" />
      </span>
      <div className="min-w-0 flex-1">
        <p className="text-sm font-medium">{notification.title}</p>
        <p className="mt-0.5 line-clamp-2 text-xs break-words text-muted-foreground">{notification.message}</p>
      </div>
      <button
        type="button"
        onClick={() => onDismiss(notification.id)}
        aria-label="Dismiss notification"
        className="shrink-0 rounded-md p-1 text-muted-foreground transition-colors hover:bg-muted hover:text-foreground"
      >
        <X className="size-3.5" />
      </button>
    </div>
  )
}
