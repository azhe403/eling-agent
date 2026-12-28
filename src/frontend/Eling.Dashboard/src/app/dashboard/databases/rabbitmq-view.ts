/**
 * The view state of one RabbitMQ vhost tab: which sub-tab is open and, for each
 * sub-tab on its own, the search text, the groups opened, the rows drawn and
 * the item picked. The page keeps it per tab, so switching sub-tabs, or
 * switching to another explorer tab and back, shows what was open before.
 */

import { RMQ_LIST_PAGE } from "./rabbitmq-browser"

export type RmqSection = "queues" | "exchanges"

export type RmqSectionView = {
  query: string
  /** How many rows of the tree are drawn; grows with "Show more". */
  limit: number
  /** The folder prefixes that are open. */
  expanded: string[]
  /** The name of the queue or exchange whose detail is beside the tree, or null. */
  selected: string | null
}

export type RmqVhostView = {
  section: RmqSection
  queues: RmqSectionView
  exchanges: RmqSectionView
}

const emptySection = (): RmqSectionView => ({ query: "", limit: RMQ_LIST_PAGE, expanded: [], selected: null })

/** The view of a vhost tab that has not been touched yet: Exchanges first, nothing open. */
export const RMQ_DEFAULT_VIEW: RmqVhostView = Object.freeze({
  section: "exchanges",
  queues: Object.freeze(emptySection()) as RmqSectionView,
  exchanges: Object.freeze(emptySection()) as RmqSectionView,
})

/** The section's view within a vhost view. */
export const rmqSectionView = (view: RmqVhostView, section: RmqSection): RmqSectionView => view[section]

/** A copy of the vhost view with one section's fields changed; the other section and the sub-tab are kept. */
export const updateRmqSection = (view: RmqVhostView, section: RmqSection, patch: Partial<RmqSectionView>): RmqVhostView => ({
  ...view,
  [section]: { ...view[section], ...patch },
})
