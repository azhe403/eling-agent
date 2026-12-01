"use client"

import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"

import type { ApikerRunResult } from "./apiker-client"

function pretty(body: string) {
  try {
    return JSON.stringify(JSON.parse(body), null, 2)
  } catch {
    return body
  }
}

function statusColor(status: number) {
  if (status < 300) return "bg-emerald-500/15 text-emerald-700 dark:text-emerald-400"
  if (status < 400) return "bg-sky-500/15 text-sky-700 dark:text-sky-400"
  if (status < 500) return "bg-amber-500/15 text-amber-700 dark:text-amber-400"
  return "bg-red-500/15 text-red-700 dark:text-red-400"
}

const BLOCK = "max-h-[50svh] overflow-auto rounded-lg bg-muted/50 p-3 font-mono text-xs whitespace-pre-wrap wrap-anywhere"

export function ResponsePanel({ result }: { result: ApikerRunResult }) {
  if (!result.ok) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>{result.timedOut ? "Request timed out" : "Request failed"}</CardTitle>
        </CardHeader>
        <CardContent className="flex flex-col gap-1">
          <p role="alert" className="text-sm text-destructive wrap-anywhere">{result.error}</p>
          <p className="text-xs text-muted-foreground">No response after {result.durationMs} ms.</p>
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
          </TabsList>
          <TabsContent value="body" className="flex flex-col gap-2">
            {result.bodyTruncated && (
              <p className="text-xs text-muted-foreground">Truncated: only the first part of the body is shown.</p>
            )}
            {result.isBinary
              ? <p className="text-sm text-muted-foreground">Binary body, not shown.</p>
              : result.body
                ? <pre className={BLOCK}>{pretty(result.body)}</pre>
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
        </Tabs>
      </CardContent>
    </Card>
  )
}
