"use client"

import { useCallback, useEffect, useState } from "react"
import { ChevronDown, ChevronRight, Link2, Send, X } from "lucide-react"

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
import { Label } from "@/components/ui/label"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { loadPageParam, savePageParam } from "@/lib/persisted-state"

import {
  apikerApi,
  type ApikerEnvironment,
  type ApikerModule,
  type ApikerNode,
  type ApikerRequest,
  type ApikerRunResult,
  type ApikerScratchEntry,
  type ApikerSpecSource,
} from "./apiker-client"
import { BaseUrlDialog } from "./BaseUrlDialog"
import { EditModuleDialog } from "./EditModuleDialog"
import { availableEnvironments, effectiveEnvironment, findEnvironment, requestUrl } from "./environments"
import { EnvironmentSelect } from "./EnvironmentSelect"
import { ParentSelect } from "./ParentSelect"
import { RequestTree } from "./RequestTree"
import { SpecBindingCard } from "./SpecBindingCard"

// A collapsed module keeps its row and drops its subtree.
function flatten(
  nodes: ApikerNode[],
  collapsed?: ReadonlySet<string>,
  depth = 0,
): Array<{ node: ApikerNode; depth: number }> {
  return nodes.flatMap((node) => [
    { node, depth },
    ...(collapsed?.has(node.id) ? [] : flatten(node.children, collapsed, depth + 1)),
  ])
}

export function Apiker() {
  const [tree, setTree] = useState<ApikerNode[]>([])
  const [selected, setSelected] = useState<string | null>(null)
  const [scratchpad, setScratchpad] = useState<ApikerScratchEntry[]>([])
  const [requestsByModule, setRequestsByModule] = useState<Record<string, ApikerRequest[]>>({})
  const [environmentsByModule, setEnvironmentsByModule] = useState<Record<string, ApikerEnvironment[]>>({})
  const [specByModule, setSpecByModule] = useState<Record<string, ApikerSpecSource | null>>({})
  const [moduleById, setModuleById] = useState<Record<string, ApikerModule | undefined>>({})
  const [editingModuleId, setEditingModuleId] = useState<string | null>(null)
  const [baseUrlDialogOpen, setBaseUrlDialogOpen] = useState(false)
  const [newModule, setNewModule] = useState("")
  const [newModuleParent, setNewModuleParent] = useState<string | null>(null)
  const [curlName, setCurlName] = useState("")
  const [curlCommand, setCurlCommand] = useState("")
  const [openApiName, setOpenApiName] = useState("")
  const [openApiUrl, setOpenApiUrl] = useState("")
  const [openApiFile, setOpenApiFile] = useState<File | null>(null)
  const [openApiDialogOpen, setOpenApiDialogOpen] = useState(false)
  const [moduleDialogOpen, setModuleDialogOpen] = useState(false)
  const [curlDialogOpen, setCurlDialogOpen] = useState(false)
  const [body, setBody] = useState("")
  const [query, setQuery] = useState("")
  const [result, setResult] = useState<ApikerRunResult | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [openTabs, setOpenTabs] = useState<Array<{ id: string; name: string; moduleId: string | null }>>([])
  const [activeTabId, setActiveTabId] = useState<string | null>(null)
  // Nothing renders from this until the tree has loaded, so reading storage in
  // the initializer cannot cause a hydration mismatch.
  const [openFolders, setOpenFolders] = useState<ReadonlySet<string>>(
    () => new Set(loadPageParam("apiker", "folders")?.split("\n") ?? []))

  // Modules start expanded, so the closed ones are what gets remembered.
  const [collapsedModules, setCollapsedModules] = useState<ReadonlySet<string>>(
    () => new Set(loadPageParam("apiker", "collapsed-modules")?.split("\n") ?? []))

  const toggleModule = (id: string) => {
    const next = new Set(collapsedModules)
    if (!next.delete(id)) next.add(id)
    setCollapsedModules(next)
    savePageParam("apiker", "collapsed-modules", [...next].join("\n"))
  }

  // Environment name picked for runs; empty follows each module's default. Like
  // the sets above, nothing renders from it until the tree has loaded.
  const [chosenEnvironment, setChosenEnvironment] = useState(
    () => loadPageParam("apiker", "environment") ?? "")

  const toggleFolder = (key: string) => {
    const next = new Set(openFolders)
    if (!next.delete(key)) next.add(key)
    setOpenFolders(next)
    savePageParam("apiker", "folders", [...next].join("\n"))
  }

  const load = useCallback(async () => {
    try {
      const [nodes, entries] = await Promise.all([apikerApi.tree(), apikerApi.scratchpad()])
      setTree(nodes)
      setScratchpad(entries)
      const ids = flatten(nodes).map(({ node }) => node.id)
      const details = await Promise.all(ids.map(async (id) => {
        try {
          return [id, await apikerApi.moduleDetail(id)] as const
        } catch {
          return [id, null] as const
        }
      }))
      setRequestsByModule(Object.fromEntries(details.map(([id, d]) => [id, d?.requests ?? []])))
      setEnvironmentsByModule(Object.fromEntries(details.map(([id, d]) => [id, d?.environments ?? []])))
      setSpecByModule(Object.fromEntries(details.map(([id, d]) => [id, d?.specSource ?? null])))
      setModuleById(Object.fromEntries(details.map(([id, d]) => [id, d?.module])))

      // A reimport can remove or rename operations, so open tabs follow the new
      // list. Skipped when a module failed to load, to avoid closing its tabs.
      if (details.every(([, d]) => d !== null)) {
        const names = new Map<string, string>([
          ...details.flatMap(([, d]) => (d?.requests ?? []).map((r) => [r.id, r.name] as const)),
          ...entries.map((e) => [e.id, e.name] as const),
        ])
        setOpenTabs((prev) => prev
          .filter((t) => names.has(t.id))
          .map((t) => ({ ...t, name: names.get(t.id) ?? t.name })))
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load Apiker")
    }
  }, [])

  useEffect(() => {
    const id = setTimeout(() => void load(), 0)
    return () => clearTimeout(id)
  }, [load])

  const selectedEnvironment = selected
    ? effectiveEnvironment(selected, moduleById, environmentsByModule)
    : null
  const selectedName = flatten(tree).find(({ node }) => node.id === selected)?.node.name
  const selectedSpec = selected ? (specByModule[selected] ?? null) : null

  const openImportDialog = () => {
    setError(null)
    setOpenApiName(selectedSpec?.title ?? "")
    setOpenApiUrl(selectedSpec?.url ?? "")
    setOpenApiFile(null)
    setOpenApiDialogOpen(true)
  }

  const createModule = async () => {
    if (!newModule.trim()) {
      setError("Isi nama module")
      return
    }
    try {
      await apikerApi.createModule(newModule.trim(), newModuleParent)
      setNewModule("")
      setNewModuleParent(null)
      setError(null)
      setModuleDialogOpen(false)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to create module")
    }
  }

  const importCurl = async () => {
    if (!curlName.trim() || !curlCommand.trim()) {
      setError("Isi nama dan perintah curl")
      return
    }
    try {
      await apikerApi.importCurl(curlName.trim(), curlCommand.trim())
      setCurlName("")
      setCurlCommand("")
      setError(null)
      setCurlDialogOpen(false)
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

  const openTab = (id: string, name: string, moduleId: string | null) => {
    setOpenTabs((prev) => (prev.some((t) => t.id === id) ? prev : [...prev, { id, name, moduleId }]))
    setActiveTabId(id)
    if (moduleId !== null) setSelected(moduleId)
  }

  const closeTab = (id: string) => {
    setOpenTabs((prev) => {
      const next = prev.filter((t) => t.id !== id)
      setActiveTabId((current) => (current === id ? (next[next.length - 1]?.id ?? null) : current))
      return next
    })
  }

  // A reimport may close the active tab; fall back to the last one still open.
  const activeTab = openTabs.find((t) => t.id === activeTabId) ?? openTabs.at(-1) ?? null

  // The selector follows what Run would hit: the open endpoint's module, or the
  // selected module while nothing is open. Scratchpad entries have no module.
  const environmentModuleId = activeTab ? activeTab.moduleId : selected
  const environmentOptions = environmentModuleId
    ? availableEnvironments(environmentModuleId, moduleById, environmentsByModule)
    : []
  const defaultEnvironment = environmentModuleId
    ? effectiveEnvironment(environmentModuleId, moduleById, environmentsByModule)
    : null
  const chosenMatch = chosenEnvironment ? findEnvironment(environmentOptions, chosenEnvironment) : undefined
  const runEnvironment = chosenMatch ?? defaultEnvironment

  const chooseEnvironment = (name: string) => {
    setChosenEnvironment(name)
    savePageParam("apiker", "environment", name)
  }

  const activeStep = activeTab?.moduleId
    ? requestsByModule[activeTab.moduleId]?.find((r) => r.id === activeTab.id)?.steps[0]
    : undefined
  const activeUrl = activeStep ? requestUrl(activeStep.pathOrUrl, runEnvironment?.environment) : null

  const run = async (requestId: string) => {
    const parsed: Record<string, string> = {}
    for (const pair of query.split("&").filter(Boolean)) {
      const index = pair.indexOf("=")
      if (index > 0) parsed[pair.slice(0, index)] = pair.slice(index + 1)
    }
    try {
      // Only a name this module really has is sent: the server would otherwise
      // fall back to the default without saying so.
      setResult(await apikerApi.run(requestId, body, parsed, chosenMatch?.environment.name ?? null))
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to run request")
    }
  }

  return (
    <>
      <DashboardHeader label="Apiker">
        {selected !== null && moduleById[selected] && (
          <Button
            variant="outline"
            className="cursor-pointer max-sm:size-8 max-sm:px-0"
            title="Base URL"
            onClick={() => setBaseUrlDialogOpen(true)}
          >
            <Link2 aria-hidden="true" />
            <span className="max-sm:sr-only">Base URL</span>
          </Button>
        )}
        {environmentModuleId && (
          <EnvironmentSelect
            options={environmentOptions}
            fallback={defaultEnvironment}
            chosen={chosenEnvironment}
            onChoose={chooseEnvironment}
          />
        )}
      </DashboardHeader>
      <div className="grid gap-4 p-4 lg:grid-cols-[280px_minmax(0,1fr)]">
        <Card className="max-h-[70svh] lg:sticky lg:top-4 lg:max-h-[calc(100svh-6rem)] lg:self-start">
          <CardHeader>
            <CardTitle className="flex items-center gap-2"><Send className="size-4" /> Modules</CardTitle>
            <CardDescription>Pick an endpoint to open it as a tab.</CardDescription>
          </CardHeader>
          <CardContent className="flex flex-col gap-2">
            <Button
              variant="outline"
              className="w-full cursor-pointer"
              onClick={() => { setError(null); setModuleDialogOpen(true) }}
            >
              New module
            </Button>
            <Button
              variant="outline"
              size="sm"
              className="w-full cursor-pointer"
              onClick={() => { setError(null); setCurlDialogOpen(true) }}
            >
              Import curl
            </Button>
          </CardContent>
          <CardContent className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
            <Button variant="outline" onClick={() => setSelected(null)} className="shrink-0 cursor-pointer">
              Scratchpad ({scratchpad.length})
            </Button>
            {scratchpad.map((entry) => (
              <Button
                key={entry.id}
                variant="ghost"
                size="xs"
                className="w-full shrink-0 cursor-pointer justify-start pl-5 font-normal text-muted-foreground"
                title={entry.name}
                onClick={() => openTab(entry.id, entry.name, null)}
              >
                <span className="truncate">{entry.name}</span>
              </Button>
            ))}
            {flatten(tree, collapsedModules).map(({ node, depth }) => {
              const requests = requestsByModule[node.id] ?? []
              const collapsible = node.children.length > 0 || requests.length > 0
              const collapsed = collapsedModules.has(node.id)
              const Chevron = collapsed ? ChevronRight : ChevronDown
              return (
                <div key={node.id} className="flex flex-col gap-1">
                  <div className="flex shrink-0 items-center" style={{ paddingLeft: depth * 16 }}>
                    {collapsible ? (
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        className="shrink-0 cursor-pointer"
                        aria-expanded={!collapsed}
                        aria-label={`${collapsed ? "Expand" : "Collapse"} ${node.name}`}
                        onClick={() => toggleModule(node.id)}
                      >
                        <Chevron className="size-3.5" aria-hidden="true" />
                      </Button>
                    ) : (
                      <span className="size-7 shrink-0" aria-hidden="true" />
                    )}
                    <Button
                      variant={selected === node.id ? "secondary" : "ghost"}
                      size="sm"
                      className="min-w-0 flex-1 cursor-pointer justify-start px-1 font-normal"
                      aria-current={selected === node.id ? "true" : undefined}
                      title={node.name}
                      onClick={() => setSelected(node.id)}
                    >
                      <span className="truncate">{node.name}</span>
                    </Button>
                  </div>
                  {!collapsed && (
                    <RequestTree
                      moduleId={node.id}
                      requests={requests}
                      indent={depth * 16 + 28}
                      openFolders={openFolders}
                      onToggle={toggleFolder}
                      onOpen={(req) => openTab(req.id, req.name, node.id)}
                    />
                  )}
                </div>
              )
            })}
          </CardContent>
        </Card>

        <div className="flex min-w-0 flex-col gap-4">
          {error && !openApiDialogOpen && !moduleDialogOpen && !curlDialogOpen && (
            <p className="text-sm text-destructive">{error}</p>
          )}

          {selected !== null && selectedName !== undefined && (
            <SpecBindingCard
              key={`${selected}:${selectedSpec?.id ?? ""}:${selectedSpec?.kind ?? ""}`}
              moduleName={selectedName}
              spec={selectedSpec}
              onChanged={load}
              onImport={openImportDialog}
              onEdit={moduleById[selected] ? () => setEditingModuleId(selected) : undefined}
            />
          )}

          {baseUrlDialogOpen && selected !== null && moduleById[selected] && (
            <BaseUrlDialog
              key={selected}
              moduleId={selected}
              moduleName={moduleById[selected].name}
              environments={environmentsByModule[selected] ?? []}
              effective={selectedEnvironment}
              inheritedFrom={selectedEnvironment && selectedEnvironment.ownerId !== selected
                ? (moduleById[selectedEnvironment.ownerId]?.name ?? selectedEnvironment.ownerId)
                : null}
              onClose={() => setBaseUrlDialogOpen(false)}
              onChanged={load}
            />
          )}

          {editingModuleId !== null && moduleById[editingModuleId] && (
            <EditModuleDialog
              module={moduleById[editingModuleId]}
              tree={tree}
              onClose={() => setEditingModuleId(null)}
              onSaved={load}
            />
          )}

          {!activeTab && (
            <p className="text-sm text-muted-foreground">No endpoint open. Pick one from the list.</p>
          )}

          {activeTab && (
            <Tabs value={activeTab.id} onValueChange={(value) => setActiveTabId(String(value))}>
              <TabsList
                aria-label="Open endpoints"
                className="max-w-full flex-wrap justify-start gap-1 group-data-horizontal/tabs:h-auto"
              >
                {openTabs.map((tab) => (
                  <div key={tab.id} className="flex items-center">
                    <TabsTrigger value={tab.id} className="h-6 cursor-pointer text-xs" title={tab.name}>
                      <span className="max-w-56 truncate">{tab.name}</span>
                    </TabsTrigger>
                    <Button
                      variant="ghost"
                      size="icon-xs"
                      className="cursor-pointer"
                      aria-label={`Close ${tab.name}`}
                      onClick={() => closeTab(tab.id)}
                    >
                      <X aria-hidden="true" />
                    </Button>
                  </div>
                ))}
              </TabsList>
              <TabsContent value={activeTab.id} className="mt-2">
                <Card>
                  <CardHeader>
                    <CardTitle className="truncate">{activeTab.name}</CardTitle>
                    <CardDescription>
                      {activeTab.moduleId
                        ? `Module: ${flatten(tree).find(({ node }) => node.id === activeTab.moduleId)?.node.name ?? activeTab.moduleId}`
                        : "Scratchpad"}
                    </CardDescription>
                  </CardHeader>
                  <CardContent className="flex flex-col items-start gap-2">
                    {activeStep && (
                      activeUrl
                        ? <p className="break-all font-mono text-xs">{activeStep.method} {activeUrl}</p>
                        : <p className="text-sm text-destructive">
                            No base URL for this request. Select its module, then use the Base URL button at the top.
                          </p>
                    )}
                    <Button size="sm" className="cursor-pointer" onClick={() => void run(activeTab.id)}>Run</Button>
                  </CardContent>
                </Card>
              </TabsContent>
            </Tabs>
          )}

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
        </div>
      </div>

      <Dialog open={moduleDialogOpen} onOpenChange={setModuleDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>New module</DialogTitle>
            <DialogDescription>
              Module baru jadi root kecuali kamu memilih parent secara eksplisit.
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            {error && <p className="text-sm text-destructive">{error}</p>}
            <Label htmlFor="apiker-new-module-name" className="text-xs font-normal text-muted-foreground">Name</Label>
            <Input
              id="apiker-new-module-name"
              value={newModule}
              onChange={(e) => setNewModule(e.target.value)}
              placeholder="Order"
            />
            <Label htmlFor="apiker-new-module-parent" className="text-xs font-normal text-muted-foreground">Parent</Label>
            <ParentSelect
              id="apiker-new-module-parent"
              options={flatten(tree).map(({ node, depth }) => ({ id: node.id, name: node.name, depth }))}
              value={newModuleParent}
              onChange={setNewModuleParent}
            />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setModuleDialogOpen(false)} className="cursor-pointer">Cancel</Button>
            <Button onClick={() => void createModule()} className="cursor-pointer">Add</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={curlDialogOpen} onOpenChange={setCurlDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Import curl</DialogTitle>
            <DialogDescription>
              Perintah curl disimpan sebagai entry Scratchpad, bukan ke module.
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            {error && <p className="text-sm text-destructive">{error}</p>}
            <Label htmlFor="apiker-curl-name" className="text-xs font-normal text-muted-foreground">Scratch name</Label>
            <Input
              id="apiker-curl-name"
              value={curlName}
              onChange={(e) => setCurlName(e.target.value)}
              placeholder="lint"
            />
            <Label htmlFor="apiker-curl-command" className="text-xs font-normal text-muted-foreground">curl command</Label>
            <Input
              id="apiker-curl-command"
              value={curlCommand}
              onChange={(e) => setCurlCommand(e.target.value)}
              placeholder="curl -X GET https://..."
            />
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setCurlDialogOpen(false)} className="cursor-pointer">Cancel</Button>
            <Button onClick={() => void importCurl()} className="cursor-pointer">Import curl</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      <Dialog open={openApiDialogOpen} onOpenChange={setOpenApiDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Import OpenAPI</DialogTitle>
            <DialogDescription>
              Modul: {flatten(tree).find(({ node }) => node.id === selected)?.node.name ?? "belum dipilih"}.
              Isi URL <code>openapi.json</code> atau upload file. Hanya OpenAPI 3.x JSON yang diterima.
              {selectedSpec && " Import ini mengganti sumber module yang sekarang."}
            </DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            {error && <p className="text-sm text-destructive">{error}</p>}
            <Label htmlFor="apiker-spec-name" className="text-xs font-normal text-muted-foreground">Spec name</Label>
            <Input
              id="apiker-spec-name"
              value={openApiName}
              onChange={(e) => setOpenApiName(e.target.value)}
              placeholder="payment-api"
            />
            <Label htmlFor="apiker-spec-url" className="text-xs font-normal text-muted-foreground">URL openapi.json</Label>
            <Input
              id="apiker-spec-url"
              value={openApiUrl}
              onChange={(e) => setOpenApiUrl(e.target.value)}
              placeholder="https://.../openapi.json"
            />
            <Label htmlFor="apiker-spec-file" className="text-xs font-normal text-muted-foreground">File .json</Label>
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
