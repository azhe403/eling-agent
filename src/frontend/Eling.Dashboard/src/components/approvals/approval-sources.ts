import { apikerApprovalSource } from "@/app/dashboard/apiker/approval-source"
import { databaseApprovalSource } from "@/app/dashboard/approvals/approval-source"

import type { ApprovalSource } from "./approval-source"

/** Every feature whose agent requests the approval dialog shows. */
export const approvalSources: readonly ApprovalSource[] = [apikerApprovalSource, databaseApprovalSource]
