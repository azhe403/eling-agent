import { describe, expect, it } from "vitest"

import { categoryOf } from "./notification-categories"
import type { ElingNotification } from "./notification-types"

const entry = (overrides: Partial<ElingNotification>): ElingNotification => ({
  id: "e1",
  kind: "activity_skills",
  level: "info",
  title: "Skill catalog changed",
  message: "m",
  source: "topic:skills",
  workspace: null,
  link: null,
  targetId: null,
  dedupeKey: null,
  createdAt: "2026-12-17T00:00:00Z",
  readAt: null,
  ...overrides,
})

describe("categoryOf", () => {
  it("maps commit lease entries by source", () => {
    expect(categoryOf(entry({ source: "commit-lease", kind: "commit_lease_acquired" }))).toBe(
      "commit_lease"
    )
  })

  it("maps commit lease entries by kind even from another source", () => {
    expect(categoryOf(entry({ source: "somewhere", kind: "commit_lease_wait" }))).toBe("commit_lease")
  })

  it("maps approvals", () => {
    expect(categoryOf(entry({ kind: "approval_pending", source: "tool-approval" }))).toBe("approval")
  })

  it("maps updates", () => {
    expect(categoryOf(entry({ kind: "update_available" }))).toBe("update")
  })

  it("falls back to activity", () => {
    expect(categoryOf(entry({}))).toBe("activity")
  })
})
