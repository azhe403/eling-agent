"use client"

import { useState } from "react"
import { Copy } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"

import type { ApikerRunResult } from "./apiker-client"
import { BinaryResponseBody } from "./BinaryResponseBody"
import { CodeEditor } from "./CodeEditor"

function pretty(body: string) {
  try {
    return JSON.stringify(JSON.parse(body), null, 2)
  } catch {
    // Truncated or invalid JSON cannot be re-serialized; indent it best-effort
    // so Pretty still differs from Raw, without reconstructing or inventing data.
    const trimmed = body.trimStart()
    if (trimmed.startsWith("{") || trimmed.startsWith("[")) return prettyLoose(body)
    return body
  }
}

/**
 * Best-effort indenter for JSON-like text that JSON.parse rejects (e.g. a body
 * truncated mid-stream): inserts line breaks/indent around structural punctuation
 * outside strings. Never adds, removes or reorders data; Raw stays verbatim.
 */
function prettyLoose(text: string): string {
  const out: string[] = []
  let indent = 0
  let inString = false
  let escaped = false
  const pad = () => "  ".repeat(Math.max(0, indent))

  for (let i = 0; i < text.length; i++) {
    const ch = text[i]
    if (inString) {
      out.push(ch)
      if (escaped) escaped = false
      else if (ch === "\\") escaped = true
      else if (ch === '"') inString = false
      continue
    }
    if (ch === '"') { inString = true; out.push(ch); continue }
    if (ch === "{" || ch === "[") {
      // Empty object/array stays compact.
      let j = i + 1
      while (j < text.length && /\s/.test(text[j])) j++
      if ((ch === "{" && text[j] === "}") || (ch === "[" && text[j] === "]")) { out.push(ch + text[j]); i = j; continue }
      indent++
      out.push(ch + "\n" + pad())
      continue
    }
    if (ch === "}" || ch === "]") {
      indent--
      out.push("\n" + pad() + ch)
      continue
    }
    if (ch === ",") { out.push(",\n" + pad()); continue }
    if (ch === ":") { out.push(": "); continue }
    if (/\s/.test(ch)) continue // drop insignificant whitespace outside strings
    out.push(ch)
  }
  return out.join("").trim()
}

function isJson(body: string) {
  try {
    JSON.parse(body)
    return true
  } catch {
    return false
  }
}

// Grows with the content, between a few lines and about half the window.
function editorHeight(text: string) {
  const lines = text.split("\n").length
  return Math.min(Math.max(lines * 19 + 16, 96), Math.round(window.innerHeight * 0.55))
}

function statusColor(status: number) {
  if (status < 300) return "bg-emerald-500/15 text-emerald-700 dark:text-emerald-400"
  if (status < 400) return "bg-sky-500/15 text-sky-700 dark:text-sky-400"
  if (status < 500) return "bg-amber-500/15 text-amber-700 dark:text-amber-400"
  return "bg-red-500/15 text-red-700 dark:text-red-400"
}

const BLOCK = "max-h-[50svh] overflow-auto rounded-lg bg-muted/50 p-3 font-mono text-xs whitespace-pre-wrap wrap-anywhere"

/** The sent request as curl, read-only, with a copy button. */
function CurlTab({ curl }: { curl: string }) {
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
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-xs text-muted-foreground">
          The request as it was sent, resolved with the environment, variables and preset.
        </p>
        <Button type="button" variant="outline" size="sm" className="cursor-pointer gap-1.5" onClick={() => void copy()}>
          <Copy aria-hidden="true" /> {copied ? "Copied" : "Copy"}
        </Button>
      </div>
      <CodeEditor label="Actual request curl" language="plaintext" height={editorHeight(curl)} value={curl} />
    </div>
  )
}

/**
 * The outcome of one run. `curl` is the request that was actually sent: it is
 * offered as a tab beside Body and Headers, and also on a failed run, where it
 * is often the only useful thing to see.
 */
export function ResponsePanel({ result, curl }: { result: ApikerRunResult; curl?: string }) {
  // Response-body viewing mode in Monaco: pretty-printed JSON or the body exactly as received.
  const [mode, setMode] = useState<"pretty" | "raw">("pretty")
  if (!result.ok) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>{result.timedOut ? "Request timed out" : "Request failed"}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-1">
          <p role="alert" className="text-sm text-destructive wrap-anywhere">{result.error}</p>
          <p className="text-xs text-muted-foreground">No response after {result.durationMs} ms.</p>
          {curl !== undefined && (
            <Tabs defaultValue="curl" className="mt-2">
              <TabsList>
                <TabsTrigger value="curl" className="cursor-pointer text-xs">Actual request</TabsTrigger>
              </TabsList>
              <TabsContent value="curl">
                <CurlTab curl={curl} />
              </TabsContent>
            </Tabs>
          )}
        </CardContent>
      </Card>
    )
  }

  const headers = Object.entries(result.headers)

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          Response
          <span className={`rounded-md px-2 py-0.5 text-xs font-semibold ${statusColor(result.statusCode)}`}>
            {result.statusCode} {result.reasonPhrase}
          </span>
          <span className="text-xs font-normal text-muted-foreground">{result.durationMs} ms</span>
        </CardTitle>
      </CardHeader>
      <CardContent>
        <Tabs defaultValue="body">
          <TabsList>
            <TabsTrigger value="body" className="cursor-pointer text-xs">Body</TabsTrigger>
            <TabsTrigger value="headers" className="cursor-pointer text-xs">Headers ({headers.length})</TabsTrigger>
            {curl !== undefined && (
              <TabsTrigger value="curl" className="cursor-pointer text-xs">Actual request</TabsTrigger>
            )}
          </TabsList>
          <TabsContent value="body" className="flex flex-col gap-2">
            {result.bodyTruncated && (
              <p className="text-xs text-muted-foreground">Truncated: only the first part of the body is shown.</p>
            )}
            {result.isBinary
              ? result.bodyBase64
                ? <BinaryResponseBody
                    bodyBase64={result.bodyBase64}
                    headers={result.headers}
                    statusCode={result.statusCode}
                    reasonPhrase={result.reasonPhrase}
                    truncated={result.bodyTruncated}
                  />
                : <p className="text-sm text-muted-foreground">Binary body, not shown.</p>
              : result.body
                ? <>
                    <div role="group" aria-label="Body format" className="flex flex-wrap items-center gap-1 rounded-lg border bg-muted/40 p-1">
                      <Button
                        type="button"
                        variant={mode === "pretty" ? "secondary" : "ghost"}
                        size="sm"
                        className="cursor-pointer text-xs"
                        aria-pressed={mode === "pretty"}
                        onClick={() => setMode("pretty")}
                      >
                        Pretty
                      </Button>
                      <Button
                        type="button"
                        variant={mode === "raw" ? "secondary" : "ghost"}
                        size="sm"
                        className="cursor-pointer text-xs"
                        aria-pressed={mode === "raw"}
                        onClick={() => setMode("raw")}
                      >
                        Raw
                      </Button>
                    </div>
                    <CodeEditor
                      key={mode}
                      label="Response body"
                      language={isJson(result.body) ? "json" : "plaintext"}
                      height={editorHeight(mode === "pretty" ? pretty(result.body) : result.body)}
                      value={mode === "pretty" ? pretty(result.body) : result.body}
                    />
                  </>
                : <p className="text-sm text-muted-foreground">Empty body.</p>}
          </TabsContent>
          <TabsContent value="headers">
            <dl className={BLOCK}>
              {headers.map(([name, value]) => (
                <div key={name}>
                  <dt className="inline text-muted-foreground">{name}: </dt>
                  <dd className="inline">{value}</dd>
                </div>
              ))}
            </dl>
          </TabsContent>
          {curl !== undefined && (
            <TabsContent value="curl">
              <CurlTab curl={curl} />
            </TabsContent>
          )}
        </Tabs>
      </CardContent>
    </Card>
  )
}
