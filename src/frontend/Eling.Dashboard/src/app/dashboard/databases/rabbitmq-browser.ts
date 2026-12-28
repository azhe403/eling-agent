/**
 * Pure helpers of the RabbitMQ browser: the peek and publish limits the backend
 * enforces too, the JSON check that runs before a publish is offered, and the
 * wording of a publish result.
 */

import type { RabbitMqPublishResult } from "./types"

export const RMQ_DEFAULT_VHOST = "/"
export const RMQ_DEFAULT_PEEK_COUNT = 10
export const RMQ_MAX_PEEK_COUNT = 50
export const RMQ_DEFAULT_PEEK_BYTES = 4096
export const RMQ_MAX_PEEK_BYTES = 65536

/** Shown under the peek button: peeking requeues, so the queue order can change. */
export const RMQ_PEEK_NOTE =
  "Peeked messages are requeued and marked redelivered; their order can change."

/** The identity of a vhost tab: one vhost of one connection. */
export const rmqVhostTabKey = (connId: string, vhost: string): string => `rmq-vhost:${connId}:${vhost}`

/** The table label of the default exchange: a tab needs a non-empty name, the broker's default exchange has none. */
export const RMQ_DEFAULT_EXCHANGE_LABEL = "(default exchange)"

/** Rows drawn at once in a vhost list; the rest wait behind "Show more", so hundreds of rows stay responsive. */
export const RMQ_LIST_PAGE = 200

/** The rows whose name contains the query, ignoring case and surrounding spaces; an empty query keeps all. */
export const filterRmqByName = <T extends { name: string }>(rows: T[], query: string): T[] => {
  const needle = query.trim().toLowerCase()
  return needle === "" ? rows : rows.filter((row) => row.name.toLowerCase().includes(needle))
}

/** The rows in name order, without touching the input. */
export const sortRmqByName = <T extends { name: string }>(rows: T[]): T[] =>
  [...rows].sort((a, b) => a.name.localeCompare(b.name))


/** A whole number inside [min, max]; anything that is not a number falls back to the default. */
const clampInt = (value: number, min: number, max: number, fallback: number): number =>
  Number.isFinite(value) ? Math.min(max, Math.max(min, Math.trunc(value))) : fallback

export const clampPeekCount = (value: number): number =>
  clampInt(value, 1, RMQ_MAX_PEEK_COUNT, RMQ_DEFAULT_PEEK_COUNT)

export const clampPeekBytes = (value: number): number =>
  clampInt(value, 1, RMQ_MAX_PEEK_BYTES, RMQ_DEFAULT_PEEK_BYTES)

/** The publish body check: the form offers Publish only while this is valid. */
export type JsonCheck = { valid: true } | { valid: false; message: string }

export const checkJsonPayload = (text: string): JsonCheck => {
  if (text.trim() === "") return { valid: false, message: "The message body is empty." }
  try {
    JSON.parse(text)
    return { valid: true }
  } catch (e) {
    return { valid: false, message: e instanceof Error ? e.message : "The message is not valid JSON." }
  }
}

/** A one-line description of a publish target, for the confirmation and the result. */
export const publishTargetLabel = (kind: "queue" | "exchange", target: string): string =>
  kind === "queue" ? `queue "${target}"` : `exchange "${target}"`

/** What the result panel says after a publish. A dropped message is named, not hidden. */
export const publishResultText = (result: RabbitMqPublishResult): string =>
  result.routed
    ? `Routed to ${publishTargetLabel(result.targetKind === "queue" ? "queue" : "exchange", result.target)}.`
    : "Not routed: no queue matched, so the broker dropped the message."

/** Publishing is offered only for a connection that grants it and is not read-only. */
export const rmqPublishAllowed = (conn?: { allowRabbitMqPublish?: boolean; readOnly?: boolean } | null): boolean =>
  !!conn?.allowRabbitMqPublish && !conn?.readOnly

/** The separator that splits a RabbitMQ name into a prefix tree. */
export const RMQ_NAME_SEPARATOR = "."

/** One node of the prefix tree: a segment of names, its own row when a name ends here, and the names below it. */
export type RmqTreeNode<T> = {
  prefix: string
  segment: string
  /** The row whose name is exactly this prefix, or null when only longer names pass through here. */
  item: T | null
  children: RmqTreeNode<T>[]
  /** How many names sit at or below this node. */
  count: number
}

type MutableNode<T> = { prefix: string; segment: string; item: T | null; children: Map<string, MutableNode<T>>; count: number }

/**
 * The names as a prefix tree, split on `separator`. A name that is both a row
 * and a prefix of longer names keeps both: its node holds the row and has
 * children. Siblings are sorted by segment.
 */
export function buildRmqTree<T extends { name: string }>(rows: T[], separator: string = RMQ_NAME_SEPARATOR): RmqTreeNode<T>[] {
  const root = new Map<string, MutableNode<T>>()
  for (const row of rows) {
    const parts = row.name.split(separator)
    let level = root
    let prefix = ""
    parts.forEach((segment, index) => {
      prefix = index === 0 ? segment : `${prefix}${separator}${segment}`
      let node = level.get(segment)
      if (!node) {
        node = { prefix, segment, item: null, children: new Map(), count: 0 }
        level.set(segment, node)
      }
      node.count += 1
      if (index === parts.length - 1) node.item = row
      level = node.children
    })
  }
  const finish = (level: Map<string, MutableNode<T>>): RmqTreeNode<T>[] =>
    [...level.values()]
      .sort((a, b) => a.segment.localeCompare(b.segment))
      .map((node) => ({
        prefix: node.prefix,
        segment: node.segment,
        item: node.item,
        count: node.count,
        children: finish(node.children),
      }))
  return finish(root)
}

/** One drawn row of the tree: a folder that opens into children, or a leaf that is one name. */
export type RmqFlatRow<T> =
  | { kind: "folder"; key: string; depth: number; prefix: string; segment: string; count: number; open: boolean }
  | { kind: "leaf"; key: string; depth: number; segment: string; item: T }

/**
 * The rows the tree draws, top to bottom. A node's leaf row comes before its
 * folder row; children are only listed under a folder that `isOpen` opens.
 */
export function flattenRmqTree<T extends { name: string }>(
  nodes: RmqTreeNode<T>[],
  isOpen: (prefix: string) => boolean,
  depth = 0,
): RmqFlatRow<T>[] {
  const rows: RmqFlatRow<T>[] = []
  for (const node of nodes) {
    if (node.item) rows.push({ kind: "leaf", key: `l:${node.item.name}`, depth, segment: node.segment, item: node.item })
    if (node.children.length > 0) {
      const open = isOpen(node.prefix)
      rows.push({ kind: "folder", key: `f:${node.prefix}`, depth, prefix: node.prefix, segment: node.segment, count: node.count, open })
      if (open) rows.push(...flattenRmqTree(node.children, isOpen, depth + 1))
    }
  }
  return rows
}
