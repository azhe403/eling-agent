import type { ReactNode } from "react"

/**
 * What a feature provides so its agent requests appear in the dashboard-wide
 * approval dialog. The dialog owns when it opens, the list and the buttons; a
 * source owns where its requests come from and how each one reads.
 *
 * To add one: write a source next to the feature, list it in
 * `approval-sources.ts`, and have the backend signal the `approvals` topic
 * when its queue changes.
 */
export interface ApprovalSource {
  id: string
  /** Names the origin on every request, e.g. "Apiker". */
  label: string
  /** A page that already lists these requests; new ones do not pop up there. */
  page?: string
  load: () => Promise<ApprovalQueue>
}

export interface ApprovalQueue {
  items: ApprovalItem[]
  /** Standing permissions that let requests pass without asking. */
  allowances: ApprovalAllowance[]
}

export interface ApprovalItem {
  /** Unique within its source. */
  id: string
  /** Read out for the list entry, e.g. "db.delete on Orders". */
  name: string
  reason: string
  createdAt: string
  /** What exactly would happen, for the person to judge. */
  details: ReactNode
  /** Marks an action that cannot be undone. */
  isDestructive?: boolean
  approveLabel?: string
  /** Extra ways to approve; the first one is preselected. */
  choices?: { label: string; options: { value: string; label: string }[] }
  approve: (choice?: string) => Promise<unknown>
  deny: () => Promise<unknown>
}

export interface ApprovalAllowance {
  id: string
  name: string
  scope: string
  expiresAt: string
  revoke: () => Promise<unknown>
}
