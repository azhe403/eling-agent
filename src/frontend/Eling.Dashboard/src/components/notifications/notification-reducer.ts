import type { ElingNotification, NotificationSnapshot } from "./notification-types"

export interface NotificationState {
  snapshot: NotificationSnapshot
  displayEnabled: boolean
}

export type NotificationAction =
  | { type: "snapshot"; snapshot: NotificationSnapshot }
  | { type: "markRead"; ids: string[] }
  | { type: "markAllRead" }
  | { type: "clear" }
  | { type: "setDisplayEnabled"; enabled: boolean }

export const emptySnapshot: NotificationSnapshot = { notifications: [], unread: 0 }

/** One entry per id, newest copy wins: a reconnect frame may repeat entries. */
function dedupe(notifications: ElingNotification[]): ElingNotification[] {
  return [...new Map(notifications.map((entry) => [entry.id, entry])).values()]
}

export function notificationReducer(
  state: NotificationState,
  action: NotificationAction
): NotificationState {
  switch (action.type) {
    case "snapshot":
      return {
        ...state,
        snapshot: {
          notifications: dedupe(action.snapshot.notifications),
          unread: action.snapshot.unread,
        },
      }
    case "markRead": {
      const ids = new Set(action.ids)
      const marked = state.snapshot.notifications.filter((entry) => ids.has(entry.id) && !entry.readAt).length
      const now = new Date().toISOString()
      return {
        ...state,
        snapshot: {
          notifications: state.snapshot.notifications.map((entry) =>
            ids.has(entry.id) && !entry.readAt ? { ...entry, readAt: now } : entry
          ),
          // The server's count covers the whole store, not just this page, so
          // the optimistic update decrements instead of recounting the page.
          unread: Math.max(0, state.snapshot.unread - marked),
        },
      }
    }
    case "markAllRead": {
      const now = new Date().toISOString()
      return {
        ...state,
        snapshot: {
          notifications: state.snapshot.notifications.map((entry) =>
            entry.readAt ? entry : { ...entry, readAt: now }
          ),
          unread: 0,
        },
      }
    }
    case "clear":
      return { ...state, snapshot: emptySnapshot }
    case "setDisplayEnabled":
      return { ...state, displayEnabled: action.enabled }
    default:
      return state
  }
}
