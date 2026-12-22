import type { ApprovalItem, ApprovalSource } from "@/components/approvals/approval-source"

import { apikerApi, type ApikerApproval, type ApikerNode } from "./apiker-client"
import { windowMethodLabel } from "./auto-allow"
import { MethodName } from "./MethodLabel"

export const APIKER_APPROVALS = "apiker"

/** Playground requests belong to no module; the backend sends an empty id for them. */
const PLAYGROUND = { "": "Playground" }

const ONCE = "0"
const WINDOW_MINUTES = [5, 15, 30, 60]

function moduleNames(nodes: ApikerNode[], names: Record<string, string> = {}): Record<string, string> {
  for (const node of nodes) {
    names[node.id] = node.name
    moduleNames(node.children, names)
  }
  return names
}

function toItem(approval: ApikerApproval, names: Record<string, string>): ApprovalItem {
  const method = approval.method.toUpperCase()
  return {
    id: approval.id,
    name: `${method} ${approval.url}`,
    reason: approval.reason,
    createdAt: approval.createdAt,
    isDestructive: method === "DELETE",
    approveLabel: "Approve and send",
    choices: {
      label: "How long to allow this method",
      options: [
        { value: ONCE, label: "Only this request" },
        ...WINDOW_MINUTES.map((minutes) => ({
          value: String(minutes),
          label: `Also allow ${method} for ${minutes === 60 ? "1 h" : `${minutes} min`}`,
        })),
      ],
    },
    details: (
      <>
        <div className="flex items-center gap-2">
          <MethodName method={method} />
          <span className="min-w-0 flex-1 font-mono text-xs wrap-anywhere">{approval.url}</span>
        </div>
        <p className="text-xs text-muted-foreground">
          {names[approval.moduleId] ?? "Unknown module"} · {approval.requestName}
        </p>
        {approval.body && (
          <pre className="max-h-40 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
            {approval.body}
          </pre>
        )}
      </>
    ),
    approve: (choice) => apikerApi.decide(approval.id, true, Number(choice ?? ONCE) || undefined),
    deny: () => apikerApi.decide(approval.id, false),
  }
}

export const apikerApprovalSource: ApprovalSource = {
  id: APIKER_APPROVALS,
  label: "Apiker",
  load: async () => {
    const [pending, windows] = await Promise.all([apikerApi.approvals(), apikerApi.autoAllow()])
    // Names only help to read the list, so a failed tree must not hide a request.
    const names = pending.length + windows.length > 0
      ? moduleNames(await apikerApi.tree("name", "asc").catch(() => []), { ...PLAYGROUND })
      : {}
    return {
      items: pending.map((approval) => toItem(approval, names)),
      allowances: windows.map((window) => ({
        id: `${window.moduleId}:${window.method ?? ""}`,
        name: names[window.moduleId] ?? window.moduleId,
        scope: windowMethodLabel(window),
        expiresAt: window.expiresAt,
        revoke: () => apikerApi.revokeAutoAllow(window.moduleId, window.method),
      })),
    }
  },
}
