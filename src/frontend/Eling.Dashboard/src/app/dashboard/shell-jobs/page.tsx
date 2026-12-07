import type { Metadata } from "next"
import { Suspense } from "react"

import { ShellJobs } from "./ShellJobs"

// The client component lives in ./ShellJobs so this file stays a Server
// Component — `metadata` can only be exported from one.
// Title is exactly `Shell Jobs`, with no `Eling Dev -` / `Background` prefix.
export const metadata: Metadata = {
  title: "Shell Jobs",
}

export default function ShellJobsPage() {
  // The page reads its sort from the URL, which needs a Suspense boundary.
  return (
    <Suspense fallback={null}>
      <ShellJobs />
    </Suspense>
  )
}
