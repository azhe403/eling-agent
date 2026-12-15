"use client"

import { useState } from "react"
import { Copy } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"

import { CodeEditor } from "./CodeEditor"

/** The last sent request as curl: read-only, copyable, secrets already masked. */
export function CurlView({ curl }: { curl: string }) {
  const [copied, setCopied] = useState(false)

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(curl)
      setCopied(true)
      setTimeout(() => setCopied(false), 1500)
    } catch (error) {
      console.warn("Could not copy the curl command", error)
    }
  }

  return (
    <Card>
      <CardContent className="flex flex-col gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <p className="text-xs text-muted-foreground">
            The request as it was sent, resolved with the environment, variables and preset.
          </p>
          <Button type="button" variant="outline" size="sm" className="cursor-pointer gap-1.5" onClick={() => void copy()}>
            <Copy aria-hidden="true" /> {copied ? "Copied" : "Copy"}
          </Button>
        </div>
        <CodeEditor label="Request curl" language="plaintext" height={240} value={curl} />
      </CardContent>
    </Card>
  )
}
