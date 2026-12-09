import type { Metadata } from "next"

import { pageTitle } from "@/lib/page-title"

import { ApprovalsView } from "./ApprovalsView"

export const metadata: Metadata = {
  title: pageTitle("Approvals"),
}

export default function ApprovalsPage() {
  return <ApprovalsView />
}
