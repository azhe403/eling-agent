"use client"

import { useEffect } from "react"
import { useRouter } from "next/navigation"

// Static export cannot serve a server redirect, so navigate on the client.
export default function Home() {
  const router = useRouter()

  useEffect(() => {
    router.replace("/dashboard")
  }, [router])

  return null
}
