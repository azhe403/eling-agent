/**
 * Wire types for the notification feed, mirroring the backend records.
 * Every SSE frame is a full snapshot, so a client never merges deltas.
 */
export type NotificationLevel = "info" | "success" | "warning" | "error"

export interface ElingNotification {
  id: string
  kind: string
  level: NotificationLevel
  title: string
  message: string
  source: string
  workspace: string | null
  link: string | null
  targetId: string | null
  dedupeKey: string | null
  createdAt: string
  readAt: string | null
}

export interface NotificationSnapshot {
  notifications: ElingNotification[]
  unread: number
}
