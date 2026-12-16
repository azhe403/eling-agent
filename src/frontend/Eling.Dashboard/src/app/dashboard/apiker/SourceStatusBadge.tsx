import { Badge } from "@/components/ui/badge"

import type { ApikerSpecSource } from "./apiker-client"

/** The source's last resolve outcome, as one badge. */
export function SourceStatusBadge({ spec }: { spec: ApikerSpecSource }) {
  switch (spec.lastStatus) {
    case "ok":
      return <Badge variant="secondary">in use</Badge>
    case "error":
      return <Badge variant="destructive">error</Badge>
    case "skipped":
      return <Badge variant="outline">skipped</Badge>
    default:
      return <Badge variant="outline">never run</Badge>
  }
}
