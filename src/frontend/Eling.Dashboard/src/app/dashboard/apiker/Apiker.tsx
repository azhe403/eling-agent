"use client"

import { useCallback, useEffect, useState } from "react"
import { Send } from "lucide-react"

import { DashboardHeader } from "@/components/dashboard-header"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"

import {
  apikerApi,
  type ApikerEnvironment,
  type ApikerNode,
  type ApikerRequest,
  type ApikerRunResult,
  type ApikerScratchEntry,
} from "./apiker-client"

function flatten(nodes: ApikerNode[], depth = 0): Array<{ node: ApikerNode; depth: number }> {
  return nodes.flatMap((node) => [{ node, depth }, ...flatten(node.children, depth + 1)])
}

export function Apiker() {
  const [tree, setTree] = useState<ApikerNode[]>([])
  const [selected, setSelected] = useState<string | null>(null)
  const [scratchpad, setScratchpad] = useState<ApikerScratchEntry[]>([])
  const [requests, setRequests] = useState<ApikerRequest[]>([])
  const [environments, setEnvironments] = useState<ApikerEnvironment[]>([])
  const [newModule, setNewModule] = useState("")
  const [newModuleParent, setNewModuleParent] = useState<string | null>(null)
  const [curlName, setCurlName] = useState("")
  const [curlCommand, setCurlCommand] = useState("")
  const [openApiName, setOpenApiName] = useState("")
  const [openApiUrl, setOpenApiUrl] = useState("")
  const [openApiFile, setOpenApiFile] = useState<File | null>(null)
  const [openApiDialogOpen, setOpenApiDialogOpen] = useState(false)
  const [body, setBody] = useState("")
  const [query, setQuery] = useState("")
  const [result, setResult] = useState<ApikerRunResult | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      const [nodes, entries] = await Promise.all([apikerApi.tree(), apikerApi.scratchpad()])
      setTree(nodes)
      setScratchpad(entries)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load Apiker")
    }
  }, [])

  useEffect(() => {
    const id = setTimeout(() => void load(), 0)
    return () => clearTimeout(id)
  }, [load])

  useEffect(() => {
    if (selected === null) return
    void apikerApi.moduleDetail(selected)
      .then((detail) => { setRequests(detail.requests); setEnvironments(detail.environments) })
      .catch((e) => setError(e instanceof Error ? e.message : "Failed to load module"))
  }, [selected])

  const createModule = async () => {
    if (!newModule.trim()) return
    try {
      await apikerApi.createModule(newModule.trim(), newModuleParent)
      setNewModule("")
      setNewModuleParent(null)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to create module")
    }
  }

  const importCurl = async () => {
    if (!curlName.trim() || !curlCommand.trim()) return
    try {
      await apikerApi.importCurl(curlName.trim(), curlCommand.trim())
      setCurlName("")
      setCurlCommand("")
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to import curl")
    }
  }

  const importOpenApi = async () => {
    if (!selected) {
      setError("Pilih module dulu sebelum import OpenAPI")
      return
    }
    if (!openApiName.trim() || (!openApiUrl.trim() && !openApiFile)) {
      setError("Isi nama dan salah satu: URL atau file openapi.json")
      return
    }
    try {
      await apikerApi.importOpenApi(selected, openApiName.trim(), openApiUrl.trim(), openApiFile)
      setOpenApiName("")
      setOpenApiUrl("")
      setOpenApiFile(null)
      setError(null)
      setOpenApiDialogOpen(false)
      await load()
      setResult(null)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to import OpenAPI")
    }
  }

  const run = async (requestId: string) => {
    const parsed: Record<string, string> = {}
    for (const pair of query.split("&").filter(Boolean)) {
      const index = pair.indexOf("=")
      if (index > 0) parsed[pair.slice(0, index)] = pair.slice(index + 1)
    }
    try {
      setResult(await apikerApi.run(requestId, body, parsed))
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to run request")
    }
  }

  return (
    <>
      <DashboardHeader label="Apiker" />
      <div className="grid gap-4 p-4 lg:grid-cols-[280px_minmax(0,1fr)]">
        <Card>
          <CardHeader>
            <CardTitle className="flex items-center gap-2"><Send className="size-4" /> Modules</CardTitle>
            <CardDescription>Pick a module to see its requests and environments.</CardDescription>
          </CardHeader>
          <CardContent className="flex flex-col gap-2">
            <Button variant="outline" onClick={() => setSelected(null)} className="cursor-pointer">
              Scratchpad ({scratchpad.length})
            </Button>
            {flatten(tree).map(({ node, depth }) => (
              <button
                key={node.id}
                className={`cursor-pointer rounded px-2 py-1 text-left text-sm hover:bg-accent ${selected === node.id ? "bg-accent" : ""}`}
                style={{ paddingLeft: 8 + depth * 16 }}
                onClick={() => setSelected(node.id)}
              >
                {node.name}
              </button>
            ))}
            <div className="mt-2 flex gap-2">
              <Input value={newModule} onChange={(e) => setNewModule(e.target.value)} placeholder="New module name" />
              <select
                className="h-9 w-24 cursor-pointer rounded border bg-background p-2 text-sm"
                value={newModuleParent ?? ""}
                onChange={(e) => setNewModuleParent(e.target.value === "" ? null : e.target.value)}
              >
                <option value="">Root</option>
                {tree.map((n) => (
                  <option key={n.id} value={n.id}>{n.name}</option>
                ))}
              </select>
              <Button onClick={() => void createModule()} className="cursor-pointer">Add</Button>
            </div>
          </CardContent>
        </Card>

        <div className="flex flex-col gap-4">
          {error && !openApiDialogOpen && <p className="text-sm text-destructive">{error}</p>}

          <Card>
            <CardHeader className="flex flex-row items-start justify-between gap-2">
              <div className="flex flex-col gap-1">
                <CardTitle>Requests</CardTitle>
                <CardDescription>Names only. Open a module to see what it can run.</CardDescription>
              </div>
              <Button
                variant="outline"
                size="sm"
                className="cursor-pointer shrink-0"
                onClick={() => { setError(null); setOpenApiDialogOpen(true) }}
              >
                Import OpenAPI
              </Button>
            </CardHeader>
            <CardContent className="flex flex-col gap-2">
              {requests.map((request) => (
                <div key={request.id} className="flex items-center justify-between gap-2 rounded border px-3 py-2 text-sm">
                  <span>{request.name}</span>
                  <Button size="sm" onClick={() => void run(request.id)} className="cursor-pointer">Run</Button>
                </div>
              ))}
              {scratchpad.length > 0 && selected === null && scratchpad.map((entry) => (
                <div key={entry.id} className="flex items-center justify-between gap-2 rounded border px-3 py-2 text-sm">
                  <span>{entry.name}</span>
                  <Button size="sm" onClick={() => void run(entry.id)} className="cursor-pointer">Run</Button>
                </div>
              ))}
              <div className="mt-2 grid gap-2 sm:grid-cols-[160px_minmax(0,1fr)_auto]">
                <Input value={curlName} onChange={(e) => setCurlName(e.target.value)} placeholder="Scratch name" />
                <Input value={curlCommand} onChange={(e) => setCurlCommand(e.target.value)} placeholder="curl -X GET https://..." />
                <Button onClick={() => void importCurl()} className="cursor-pointer">Import curl</Button>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>Run inputs</CardTitle>
              <CardDescription>Body and query are per-call only; agents use the same inputs.</CardDescription>
            </CardHeader>
            <CardContent className="grid gap-2 sm:grid-cols-2">
              <Input value={body} onChange={(e) => setBody(e.target.value)} placeholder="Body (optional)" />
              <Input value={query} onChange={(e) => setQuery(e.target.value)} placeholder="a=1&b=2" />
            </CardContent>
          </Card>

          {result && (
            <Card>
              <CardHeader><CardTitle>Result</CardTitle></CardHeader>
              <CardContent className="text-sm">
                <p>Status: {result.statusCode} · {result.durationMs} ms</p>
                <pre className="mt-2 max-h-96 overflow-auto rounded bg-muted p-2 text-xs">{result.body ?? result.error}</pre>
              </CardContent>
            </Card>
          )}

          {environments.length > 0 && (
            <Card>
              <CardHeader><CardTitle>Environments</CardTitle></CardHeader>
              <CardContent className="text-sm">
                {environments.map((env) => (
                  <p key={env.id}>{env.name} — {env.baseUrl}{env.isDefault ? " (default)" : ""}</p>
                ))}
              </CardContent>
            </Card>
          )}
        </div>
      </div>

      <Dialog open={openApiDialogOpen} onOpenChange={setOpenApiDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Import OpenAPI</DialogTitle>
            <DialogDescription>
              Modul: {flatten(tree).find(({ node }) => node.id === selected)?.node.name ?? "belum dipilih"}.
              Isi URL <code>openapi.json</code> atau upload file. Hanya OpenAPI 3.x JSON yang diterima.
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            {error && <p className="text-sm text-destructive">{error}</p>}
            <label htmlFor="apiker-spec-name" className="text-xs text-muted-foreground">Spec name</label>
            <Input
              id="apiker-spec-name"
              value={openApiName}
              onChange={(e) => setOpenApiName(e.target.value)}
              placeholder="payment-api"
            />
            <label htmlFor="apiker-spec-url" className="text-xs text-muted-foreground">URL openapi.json</label>
            <Input
              id="apiker-spec-url"
              value={openApiUrl}
              onChange={(e) => setOpenApiUrl(e.target.value)}
              placeholder="https://.../openapi.json"
            />
            <label htmlFor="apiker-spec-file" className="text-xs text-muted-foreground">File .json</label>
            <Input
              id="apiker-spec-file"
              type="file"
              accept=".json,application/json"
              onChange={(e) => setOpenApiFile(e.target.files?.[0] ?? null)}
            />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setOpenApiDialogOpen(false)} className="cursor-pointer">Cancel</Button>
            <Button onClick={() => void importOpenApi()} className="cursor-pointer">Import OpenAPI</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  )
}
