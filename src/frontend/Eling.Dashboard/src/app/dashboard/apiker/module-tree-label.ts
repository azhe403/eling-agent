import type { ApikerNode } from "./apiker-client"

/** The tree row label: the name, with the description in parentheses when set. */
export function moduleTreeLabel(node: ApikerNode): string {
  const description = node.description?.trim()
  return description ? `${node.name} (${description})` : node.name
}
