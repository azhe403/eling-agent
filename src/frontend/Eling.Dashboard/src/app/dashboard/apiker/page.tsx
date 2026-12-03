import { Suspense } from "react"
import type { Metadata } from "next"
import { Apiker } from "./Apiker"
import { pageTitle } from "@/lib/page-title"

export const metadata: Metadata = {
  title: pageTitle("Apiker"),
}

export default function ApikerPage() {
  // Apiker reads the active tab from the URL, which needs a Suspense boundary.
  return (
    <Suspense fallback={null}>
      <Apiker />
    </Suspense>
  )
}
