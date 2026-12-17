import type { Metadata } from "next"
import { Suspense } from "react"

import { ShellJobs } from "./ShellJobs"
import { pageTitle } from "@/lib/page-title"

// The client component lives in ./ShellJobs so this file stays a Server
// Component — `metadata` can only be exported from one.
// Same shape as every other route: "Eling - Shell Jobs" (or "Eling Dev - ...").
export const metadata: Metadata = {
  title: pageTitle("Shell Jobs"),
}

export default function ShellJobsPage() {
  // The page reads its sort from the URL, which needs a Suspense boundary.
  return (
    <Suspense fallback={null}>
      <ShellJobs />
    </Suspense>
  )
}
