import type { Metadata } from "next"
import { pageTitle } from "@/lib/page-title"

import { ShellJobs } from "./ShellJobs"

// The client component lives in ./ShellJobs so this file stays a Server
// Component — `metadata` can only be exported from one.
export const metadata: Metadata = {
  title: pageTitle("Shell Jobs"),
}

export default function ShellJobsPage() {
  return <ShellJobs />
}
