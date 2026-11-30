import type { Metadata } from "next"
import { Apiker } from "./Apiker"
import { pageTitle } from "@/lib/page-title"

export const metadata: Metadata = {
  title: pageTitle("Apiker"),
}

export default function ApikerPage() {
  return <Apiker />
}
