import type { ApprovalSource } from "@/components/approvals/approval-source"
import { Badge } from "@/components/ui/badge"

import { approvalsApi, isDestructiveOperation } from "./approvals-client"
import { PayloadDetails } from "./PayloadDetails"

/** SQL, DDL and Redis writes. Their grants are managed on the Approvals page. */
export const databaseApprovalSource: ApprovalSource = {
  id: "database",
  label: "Database",
  page: "/dashboard/approvals",
  load: async () => {
    const { requests } = await approvalsApi.list()
    return {
      items: requests.map((request) => ({
        id: request.id,
        name: `${request.operation} on ${request.connectionName}`,
        reason: request.reason,
        createdAt: request.createdAt,
        isDestructive: isDestructiveOperation(request.operation),
        details: (
          <>
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono text-xs font-medium">{request.operation}</span>
              <span className="min-w-0 text-sm wrap-anywhere">{request.connectionName}</span>
              <Badge variant={request.environment === "Production" ? "destructive" : "outline"}>
                {request.environment}
              </Badge>
            </div>
            <PayloadDetails payload={request.payload} />
          </>
        ),
        approve: () => approvalsApi.approve(request.id),
        deny: () => approvalsApi.deny(request.id),
      })),
      allowances: [],
    }
  },
}
