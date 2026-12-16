"use client"

import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useReducer,
  useRef,
  useState,
} from "react"

import { apiFetch } from "@/lib/api"

import { NotificationToasts } from "./notification-toasts"
import { emptySnapshot, notificationReducer } from "./notification-reducer"
import type { ElingNotification, NotificationSnapshot } from "./notification-types"
import {
  PUSH_ENABLED_KEY,
  hasPushSubscription,
  sendTestPush as sendTestPushRequest,
  subscribeToPush,
  unsubscribeFromPush,
} from "./web-push"

/** Per-browser opt-in: the feed is always recorded, its toasts are not. */
export const DISPLAY_ENABLED_KEY = "eling.notifications.enabled"

const MAX_TOASTS = 4

interface NotificationContextValue {
  notifications: ElingNotification[]
  unread: number
  displayEnabled: boolean
  setDisplayEnabled: (enabled: boolean) => void
  markRead: (ids: string[]) => void
  markAllRead: () => void
  clear: () => void
  toasts: ElingNotification[]
  dismissToast: (id: string) => void
  pushEnabled: boolean
  pushBusy: boolean
  pushStatus: string | null
  setPushEnabled: (enabled: boolean) => void
  sendTestPush: () => void
}

const NotificationContext = createContext<NotificationContextValue | null>(null)

export function useNotifications(): NotificationContextValue {
  const value = useContext(NotificationContext)
  if (!value) throw new Error("useNotifications must be used inside NotificationProvider")
  return value
}

/**
 * Owns the feed for the whole dashboard: one SSE connection, the history read,
 * the per-browser display flag, and the toast stack. Mounted in the dashboard
 * layout so every page shares one subscription.
 */
export function NotificationProvider({ children }: { children: React.ReactNode }) {
  const [state, dispatch] = useReducer(notificationReducer, {
    snapshot: emptySnapshot,
    displayEnabled: false,
  })
  const [toasts, setToasts] = useState<ElingNotification[]>([])
  // Browser push is a second, opt-in channel: the flag is per browser, the
  // subscription lives in the backend, and this state is only the UI mirror.
  const [push, setPush] = useState<{ enabled: boolean; busy: boolean; status: string | null }>({
    enabled: false,
    busy: false,
    status: null,
  })
  // Refs keep the long-lived EventSource handler from re-subscribing on render.
  const enabledRef = useRef(false)
  const seenRef = useRef<Set<string>>(new Set())

  const dismissToast = useCallback((id: string) => {
    setToasts((current) => current.filter((toast) => toast.id !== id))
  }, [])

  useEffect(() => {
    enabledRef.current = window.localStorage.getItem(DISPLAY_ENABLED_KEY) === "true"
    dispatch({ type: "setDisplayEnabled", enabled: enabledRef.current })

    let cancelled = false
    void apiFetch<NotificationSnapshot>("/api/notifications?limit=50")
      .then((snapshot) => {
        if (cancelled) return
        seenRef.current = new Set(snapshot.notifications.map((entry) => entry.id))
        dispatch({ type: "snapshot", snapshot })
      })
      .catch((error) => console.warn("[notifications] history load failed", error))
    return () => {
      cancelled = true
    }
  }, [])

  // A stored opt-in only counts while the browser still holds the
  // subscription; a cleared browser profile must not show "on".
  useEffect(() => {
    if (window.localStorage.getItem(PUSH_ENABLED_KEY) !== "true") return
    let cancelled = false
    void hasPushSubscription().then((subscribed) => {
      if (cancelled) return
      if (!subscribed) window.localStorage.removeItem(PUSH_ENABLED_KEY)
      setPush((current) => ({ ...current, enabled: subscribed }))
    })
    return () => {
      cancelled = true
    }
  }, [])

  useEffect(() => {
    if (typeof window === "undefined") return
    let source: EventSource | null = null
    try {
      source = new EventSource("/api/events/notifications")
      source.onmessage = (event) => {
        if (!event.data || event.data === "connected") return
        try {
          const snapshot = JSON.parse(event.data) as NotificationSnapshot
          const fresh = snapshot.notifications.filter((entry) => !seenRef.current.has(entry.id))
          seenRef.current = new Set(snapshot.notifications.map((entry) => entry.id))
          dispatch({ type: "snapshot", snapshot })
          // Only needs-attention entries toast, and only once the person
          // enabled display in this browser.
          if (enabledRef.current) {
            const newest = fresh.filter((entry) => entry.readAt === null)
            if (newest.length > 0) {
              setToasts((current) => [...current, ...newest].slice(-MAX_TOASTS))
            }
          }
        } catch (error) {
          console.warn("[notifications] malformed frame", event.data, error)
        }
      }
    } catch (error) {
      console.error("[notifications] stream init failed", error)
    }
    return () => source?.close()
  }, [])

  const setDisplayEnabled = useCallback((enabled: boolean) => {
    enabledRef.current = enabled
    window.localStorage.setItem(DISPLAY_ENABLED_KEY, String(enabled))
    dispatch({ type: "setDisplayEnabled", enabled })
  }, [])

  const markRead = useCallback((ids: string[]) => {
    if (ids.length === 0) return
    dispatch({ type: "markRead", ids })
    void apiFetch<NotificationSnapshot>("/api/notifications/read", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ ids }),
    })
      .then((snapshot) => dispatch({ type: "snapshot", snapshot }))
      .catch((error) => console.warn("[notifications] mark read failed", error))
  }, [])

  const markAllRead = useCallback(() => {
    dispatch({ type: "markAllRead" })
    void apiFetch<NotificationSnapshot>("/api/notifications/read-all", { method: "POST" })
      .then((snapshot) => dispatch({ type: "snapshot", snapshot }))
      .catch((error) => console.warn("[notifications] mark all read failed", error))
  }, [])

  const clear = useCallback(() => {
    dispatch({ type: "clear" })
    void apiFetch<void>("/api/notifications", { method: "DELETE" }).catch((error) =>
      console.warn("[notifications] clear failed", error)
    )
  }, [])

  const setPushEnabled = useCallback((enabled: boolean) => {
    setPush((current) => ({ ...current, busy: true, status: null }))
    void (async () => {
      if (enabled) {
        const result = await subscribeToPush()
        if (result.ok) {
          window.localStorage.setItem(PUSH_ENABLED_KEY, "true")
          setPush({ enabled: true, busy: false, status: "Browser push is on for this device." })
          return
        }

        setPush({
          enabled: false,
          busy: false,
          status:
            result.reason === "denied"
              ? "Notification permission was denied - allow it in the browser settings first."
              : (result.message ?? "Browser push could not be enabled."),
        })
        return
      }

      const cleared = await unsubscribeFromPush()
      if (cleared) window.localStorage.removeItem(PUSH_ENABLED_KEY)
      setPush({
        enabled: !cleared,
        busy: false,
        status: cleared ? "Browser push is off." : "Browser push could not be turned off.",
      })
    })()
  }, [])

  const sendTestPush = useCallback(() => {
    setPush((current) => ({ ...current, busy: true, status: null }))
    void sendTestPushRequest()
      .then((counts) =>
        setPush((current) => ({
          ...current,
          busy: false,
          status:
            `Test push sent to ${counts.sent} device(s)` +
            (counts.failed > 0 ? `, ${counts.failed} failed` : "") +
            ".",
        }))
      )
      .catch((error) => {
        console.warn("[push] test send failed", error)
        setPush((current) => ({ ...current, busy: false, status: "The test push could not be sent." }))
      })
  }, [])

  const value = useMemo<NotificationContextValue>(
    () => ({
      notifications: state.snapshot.notifications,
      unread: state.snapshot.unread,
      displayEnabled: state.displayEnabled,
      setDisplayEnabled,
      markRead,
      markAllRead,
      clear,
      toasts,
      dismissToast,
      pushEnabled: push.enabled,
      pushBusy: push.busy,
      pushStatus: push.status,
      setPushEnabled,
      sendTestPush,
    }),
    [
      state.snapshot,
      state.displayEnabled,
      setDisplayEnabled,
      markRead,
      markAllRead,
      clear,
      toasts,
      dismissToast,
      push,
      setPushEnabled,
      sendTestPush,
    ]
  )

  return (
    <NotificationContext.Provider value={value}>
      {children}
      <NotificationToasts toasts={toasts} onDismiss={dismissToast} />
    </NotificationContext.Provider>
  )
}
