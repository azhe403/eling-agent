import { describe, expect, it } from "vitest"

import { emptySnapshot, notificationReducer, type NotificationState } from "./notification-reducer"
import type { ElingNotification } from "./notification-types"

const entry = (overrides: Partial<ElingNotification> = {}): ElingNotification => ({
  id: "01a",
  kind: "approval_pending",
  level: "warning",
  title: "Approval waiting",
  message: "m",
  source: "tool-approval",
  workspace: null,
  link: null,
  targetId: null,
  dedupeKey: null,
  createdAt: "2026-12-14T00:00:00Z",
  readAt: null,
  ...overrides,
})

const state = (notifications = [entry()], unread = 1): NotificationState => ({
  snapshot: { notifications, unread },
  displayEnabled: false,
})

describe("notificationReducer", () => {
  it("replaces the state on a snapshot and dedupes by id", () => {
    const next = notificationReducer(state(), {
      type: "snapshot",
      snapshot: { notifications: [entry(), entry({ title: "newer" })], unread: 3 },
    })

    expect(next.snapshot.notifications).toHaveLength(1)
    expect(next.snapshot.notifications[0].title).toBe("newer")
    expect(next.snapshot.unread).toBe(3)
  })

  it("marks ids read optimistically and decrements the server count", () => {
    const next = notificationReducer(state(), { type: "markRead", ids: ["01a"] })

    expect(next.snapshot.notifications[0].readAt).not.toBeNull()
    expect(next.snapshot.unread).toBe(0)
  })

  it("marks everything read", () => {
    const next = notificationReducer(state([entry(), entry({ id: "01b" })], 2), {
      type: "markAllRead",
    })

    expect(next.snapshot.unread).toBe(0)
    expect(next.snapshot.notifications.every((item) => item.readAt)).toBe(true)
  })

  it("clears the feed", () => {
    expect(notificationReducer(state(), { type: "clear" }).snapshot).toEqual(emptySnapshot)
  })

  it("carries the display flag", () => {
    expect(notificationReducer(state(), { type: "setDisplayEnabled", enabled: true }).displayEnabled).toBe(
      true
    )
  })
})
