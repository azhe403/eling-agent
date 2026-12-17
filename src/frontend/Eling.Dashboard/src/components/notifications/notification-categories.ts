/**
 * The filter buckets the notification panel offers. Every entry already
 * carries the data needed to place it - kind and source - so a new producer
 * category is a mapping here, never a model change or a migration of the
 * stored feed.
 */
import type { ElingNotification } from "./notification-types"

export type NotificationCategory = "commit_lease" | "approval" | "update" | "activity"

export const CATEGORY_LABELS: Record<NotificationCategory, string> = {
  commit_lease: "Commit lease",
  approval: "Approvals",
  update: "Updates",
  activity: "Activity",
}

/** The chip an entry belongs to, derived from fields already on the wire. */
export function categoryOf(entry: ElingNotification): NotificationCategory {
  if (entry.source === "commit-lease" || entry.kind.startsWith("commit_lease")) return "commit_lease"
  if (entry.kind.startsWith("approval")) return "approval"
  if (entry.kind === "update_available") return "update"
  return "activity"
}
