"use client"

import { useCallback, useEffect, useMemo, useRef, useState, type CSSProperties } from "react"
import { ChevronDown, ChevronRight, FolderPlus, List, Menu, Send, ShieldQuestion, Terminal } from "lucide-react"

import { useApprovalDialog } from "@/components/approvals/approval-provider"
import { DashboardHeader } from "@/components/dashboard-header"
import { subscribeDashboardEvents } from "@/hooks/dashboard-events"
import { useMediaQuery } from "@/hooks/use-media-query"
import { XL_BREAKPOINT } from "@/lib/constants"
import { Button } from "@/components/ui/button"
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Tabs, TabsContent } from "@/components/ui/tabs"
import { ApiError } from "@/lib/api"
import { loadPageParam, savePageParam, usePersistedState } from "@/lib/persisted-state"
import { applyTreeChange, EMPTY_TREE_STATE } from "./tree-state"

import {
  apikerApi,
  type ApikerEnvironment,
  type ApikerTreeStateChange,
  type ApikerTreeState,
  type ApikerModule,
  type ApikerNode,
  type ApikerRequest,
  type ApikerRunResult,
  type ApikerPreset,
  type ApikerQueryInPath,
  type ApikerScratchEntry,
  type ApikerSpecSource,
} from "./apiker-client"
import { EndpointTabList } from "./EndpointTabList"
import { ImportCurlDialog } from "./ImportCurlDialog"
import { NewEndpointDialog } from "./NewEndpointDialog"
import { availableEnvironments, effectiveEnvironment, findEnvironment } from "./environments"
import {
  chosenForModule,
  parseEnvironmentChoices,
  rememberChoice,
  type EnvironmentChoices,
} from "./environment-choices"
import { EnvironmentSelect } from "./EnvironmentSelect"
import { ModuleRowActions } from "./ModuleRowActions"
import { canNestUnder } from "./module-depth"
import { moduleTreeLabel } from "./module-tree-label"
import { ModuleSettings } from "./ModuleSettings"
import { PresetNameDialog, copyNameFor } from "./PresetNameDialog"
import { inheritedHeaders } from "./header-text"
import { isModuleTab, moduleTabId } from "./module-tabs"
import { ParentSelect } from "./ParentSelect"
import { buildRun, emptyInputs, parseInputsObject, parseStoredInputs, pruneInputs, serializeInputs, tabInputs, type RequestInputs } from "./request-inputs"
import { PresetTabRow } from "./PresetTabRow"
import { RequestPanel, showsBody } from "./RequestPanel"
import { childTabId, fallbackTabId, parseStoredTabs, pruneTabs, serializeTabs, type OpenTab } from "./tabs-state"
import { RequestTree, TREE_ROW } from "./RequestTree"
import { ScratchpadTree } from "./ScratchpadTree"
import { duplicateApi, presetsApi } from "./apiker-client"
import { ResponsePanel } from "./ResponsePanel"
import { APIKER_APPROVALS } from "./approval-source"
import { clampSidebarWidth, SIDEBAR_WIDTH, SidebarResizer } from "./SidebarResizer"
import { TabContextMenu } from "./TabContextMenu"
import { isTransientError, RETRY_MAX_ATTEMPTS, useAutoRetry } from "./use-auto-retry"
import { usePresetAutosave } from "./use-preset-autosave"
import { SourceTrackingNotice } from "./SourceTrackingNotice"
import { hasLocalEdits, isTrackedByUrlSource } from "./source-tracking"

function without<T>(record: Record<string, T>, key: string): Record<string, T> {
  return Object.fromEntries(Object.entries(record).filter(([k]) => k !== key))
}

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
  // Restored from the last visit. Nothing renders from the saved tabs or
  // selection until the tree has loaded, so the first render matches the server's.
  const [selected, setSelected] = useState<string | null>(() => loadPageParam("apiker", "selected"))
  const [loaded, setLoaded] = useState(false)
  const [scratchpad, setScratchpad] = useState<ApikerScratchEntry[]>([])
  const [scratchFolders, setScratchFolders] = useState<string[]>([])
  const [presetsByRequest, setPresetsByRequest] = useState<Record<string, ApikerPreset[]>>({})
  // What each preset sub tab last agreed on with the server: its inputs and the
  // preset version they were saved with. An empty version means the tab must be
  // reviewed by a person before anything is written.
  const [presetBases, setPresetBases] = useState<Record<string, { inputs: string; updatedAt: string }>>({})
  const [requestsByModule, setRequestsByModule] = useState<Record<string, ApikerRequest[]>>({})
  const [environmentsByModule, setEnvironmentsByModule] = useState<Record<string, ApikerEnvironment[]>>({})
  const [specByModule, setSpecByModule] = useState<Record<string, ApikerSpecSource[]>>({})
  const [moduleById, setModuleById] = useState<Record<string, ApikerModule | undefined>>({})
  // Module tabs with unsaved edits, and the one waiting for a discard answer.
  const [dirtyModules, setDirtyModules] = useState<ReadonlySet<string>>(() => new Set())
  const [closingTabIds, setClosingTabIds] = useState<string[] | null>(null)
  // The tab strip menu: where it opened, and on which tab.
  const [tabMenu, setTabMenu] = useState<{ x: number; y: number; tabId: string } | null>(null)
  // The preset being renamed or duplicated, and its dialog's own state.
  const [presetDialog, setPresetDialog] = useState<{ mode: "duplicate" | "rename"; preset: ApikerPreset } | null>(null)
  const [presetDialogFailure, setPresetDialogFailure] = useState<string | null>(null)
  const [presetDialogBusy, setPresetDialogBusy] = useState(false)
  // The preset whose delete confirmation is open.
  const [presetToDelete, setPresetToDelete] = useState<ApikerPreset | null>(null)
  // The request or Playground entry waiting for the delete confirmation.
  const [deleting, setDeleting] = useState<{ kind: "request" | "entry"; id: string; name: string } | null>(null)
  // A copy of a URL-sourced spec item leaves the sync; duplicating it asks
  // first and offers a preset instead, which keeps the request synced.
  const [confirmingDuplicate, setConfirmingDuplicate] = useState(false)
  const [presetName, setPresetName] = useState("")
  // The last sent request as curl, per request tab; the response panel shows it.
  const [curlByTab, setCurlByTab] = useState<Record<string, string>>({})
  const agentRequests = useApprovalDialog(APIKER_APPROVALS)
  const [newModule, setNewModule] = useState("")
  const [newModuleParent, setNewModuleParent] = useState<string | null>(null)
  const [moduleDialogOpen, setModuleDialogOpen] = useState(false)
  const [curlDialogOpen, setCurlDialogOpen] = useState(false)
  // The module and folder a New endpoint dialog was opened from.
  const [newEndpoint, setNewEndpoint] = useState<{ moduleId: string; folder: string | null } | null>(null)
  // The target the curl dialog starts on; null is the Playground.
  const [curlInitialModule, setCurlInitialModule] = useState<string | null>(null)
  // The folder inside that target the request lands in, when the dialog was
  // opened from a folder row.
  const [curlInitialFolder, setCurlInitialFolder] = useState<string | null>(null)
  // Inputs, results and in-flight runs all belong to one tab, so nothing typed
  // or received for one endpoint can show up on, or be sent with, another.
  // What was typed is kept on the server per tab, so a reload or another
  // browser sees it. Saving waits until the stored copy has been read, or an
  // empty first render would overwrite it.
  const [inputsByTab, setInputsByTab] = useState<Record<string, RequestInputs>>({})
  const [inputsHydrated, setInputsHydrated] = useState(false)
  // The exact object the server copy was read into; the save effect must not
  // write it straight back, because a leave-flush from the previous page may
  // still be landing and this write would overwrite it with the older copy.
  const hydratedInputs = useRef<Record<string, RequestInputs> | null>(null)
  // A failed tab-inputs write is shown with a retry instead of vanishing.
  const [inputsSaveFailure, setInputsSaveFailure] = useState<string | null>(null)
  const isWide = useMediaQuery(`(min-width: ${XL_BREAKPOINT}px)`)
  const [modulesOpen, setModulesOpen] = useState(false)

  // Escape closes the overlay; no-op when it is closed.
  useEffect(() => {
    if (!modulesOpen) return
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") setModulesOpen(false)
    }
    window.addEventListener("keydown", onKeyDown)
    return () => window.removeEventListener("keydown", onKeyDown)
  }, [modulesOpen])
  const [resultByTab, setResultByTab] = useState<Record<string, ApikerRunResult>>({})
  const [sendingTabs, setSendingTabs] = useState<ReadonlySet<string>>(() => new Set())
  const [error, setError] = useState<string | null>(null)
  /** The last full load failed; the live stream reconnecting retries it. */
  const loadFailed = useRef(false)
  /** Consecutive failed loads, the step of the retry backoff. */
  const [loadFailures, setLoadFailures] = useState(0)
  /** The failure behind the retry ladder, kept whole so its kind can be read. */
  const [loadFailure, setLoadFailure] = useState<{ error: unknown } | null>(null)
  const [openTabs, setOpenTabs] = useState<OpenTab[]>(
    () => parseStoredTabs(loadPageParam("apiker", "tabs")))
  const [activeTabId, setActiveTabId] = usePersistedState<string>(
    { page: "apiker", param: "tab", defaultValue: "" })

  useEffect(() => savePageParam("apiker", "tabs", serializeTabs(openTabs)), [openTabs])
  useEffect(() => savePageParam("apiker", "selected", selected), [selected])
  useEffect(() => {
    let cancelled = false
    apikerApi.inputs()
      .then(({ inputs }) => {
        if (cancelled) return
        // Anything typed while the request was in flight wins over the stored copy.
        setInputsByTab((typed) => {
          const next = { ...parseStoredInputs(inputs), ...typed }
          // Only when nothing was typed during the read is next exactly the
          // server copy; then it must not be saved straight back.
          hydratedInputs.current = Object.keys(typed).length === 0 ? next : null
          return next
        })
      })
      .catch(() => {
        // Nothing stored yet, or the server is unreachable: start empty.
      })
      .finally(() => {
        if (!cancelled) setInputsHydrated(true)
      })
    return () => { cancelled = true }
  }, [])

  useEffect(() => {
    if (!inputsHydrated || inputsByTab === hydratedInputs.current) return
    // A tab pruned away (a deleted request, a preset replaced by a reimport)
    // is not written back: its id would otherwise live on in inputs.json.
    const payload = serializeInputs(pruneInputs(inputsByTab, new Set(openTabs.map((t) => t.id)))) ?? "{}"
    const id = setTimeout(() => {
      apikerApi.saveInputs(payload)
        .then(() => setInputsSaveFailure(null))
        .catch((e: unknown) => {
          setInputsSaveFailure(e instanceof Error ? e.message : "Could not save the tab inputs")
        })
    }, 600)
    // A reload or close inside the debounce window would drop the last edit, and
    // the next visit would restore the older value - a preset saved afterwards
    // would capture it one step behind. keepalive lets the write finish after
    // the page is gone.
    const flush = () => {
      if (inputsByTab === hydratedInputs.current) return
      apikerApi.saveInputs(payload, true).catch((e: unknown) => {
        console.error("Failed to flush the Apiker inputs while leaving the page", e)
      })
    }
    window.addEventListener("pagehide", flush)
    return () => {
      clearTimeout(id)
      window.removeEventListener("pagehide", flush)
    }
  }, [inputsByTab, inputsHydrated, openTabs])
  // Nothing renders from this until the tree has loaded, so reading storage in
  // the initializer cannot cause a hydration mismatch.
  // The tree position is shared through the server, so every window and host sees
  // the same one. A click applies locally first and saves; the stream re-reads it.
  const [treeState, setTreeState] = useState<ApikerTreeState>(EMPTY_TREE_STATE)
  const openFolders = useMemo(() => new Set(treeState.openFolders), [treeState.openFolders])
  const collapsedModules = useMemo(() => new Set(treeState.collapsedModules), [treeState.collapsedModules])
  const scratchOpen = useMemo(() => new Set(treeState.openScratchFolders), [treeState.openScratchFolders])

  const loadTreeState = useCallback(async () => {
    try {
      setTreeState(await apikerApi.treeState())
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load the tree position")
    }
  }, [])

  const changeTreeNode = async (change: ApikerTreeStateChange) => {
    setTreeState((prev) => applyTreeChange(prev, change))
    try {
      await apikerApi.setTreeNode(change)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save the tree position")
      void loadTreeState()
    }
  }

  // Modules start expanded, so the closed ones are what gets remembered.
  const toggleModule = (id: string) =>
    changeTreeNode({ section: "collapsedModules", key: id, open: collapsedModules.has(id) })

  const setScratchFolderOpen = (path: string, open: boolean) =>
    changeTreeNode({ section: "openScratchFolders", key: path, open })

  const setScratchCollapsed = (collapsed: boolean) =>
    changeTreeNode({ section: "scratchCollapsed", open: !collapsed })

  // Per-module environment picks ("" = Default) and the last name picked anywhere,
  // which a module without its own pick follows.
  const [environmentChoices, setEnvironmentChoices] = useState<EnvironmentChoices>(
    () => parseEnvironmentChoices(loadPageParam("apiker", "environment-by-module")))
  const [lastChosenEnvironment, setLastChosenEnvironment] = useState(
    () => loadPageParam("apiker", "environment") ?? "")

  const [savedSidebarWidth, setSidebarWidth] = useState(() => {
    const saved = loadPageParam("apiker", "sidebar-width")
    return saved === null ? SIDEBAR_WIDTH.initial : clampSidebarWidth(Number(saved))
  })

  const toggleFolder = (key: string) =>
    changeTreeNode({ section: "openFolders", key, open: !openFolders.has(key) })

  // How stored paths show their query; the path view re-reads it on each load.
  const [queryInPath, setQueryInPath] = useState<ApikerQueryInPath>("keep")
  const changeQueryInPath = async (setting: ApikerQueryInPath) => {
    try {
      const saved = await apikerApi.saveQueryInPath(setting)
      setQueryInPath(saved.queryInPath ?? "keep")
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save the query setting")
    }
  }

  const load = useCallback(async () => {
    try {
      const [nodes, entries, folders, presets, config, position] = await Promise.all([
        apikerApi.tree(), apikerApi.scratchpad(), apikerApi.scratchFolders(),
        presetsApi.all(), apikerApi.config().catch(() => null), apikerApi.treeState()])
      if (config) setQueryInPath(config.queryInPath ?? "keep")
      setTreeState(position)
      setTree(nodes)
      setScratchpad(entries)
      setScratchFolders(folders)
      setPresetsByRequest(presets.reduce<Record<string, ApikerPreset[]>>((byRequest, preset) => {
        (byRequest[preset.requestId] ??= []).push(preset)
        return byRequest
      }, {}))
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
      setSpecByModule(Object.fromEntries(details.map(([id, d]) => [id, d?.specSources ?? []])))
      setModuleById(Object.fromEntries(details.map(([id, d]) => [id, d?.module])))

      // A reimport can remove or rename operations, so open tabs follow the new
      // list. Skipped when a module failed to load, to avoid closing its tabs.
      if (details.every(([, d]) => d !== null)) {
        const names = new Map<string, string>([
          ...flatten(nodes).map(({ node }) => [moduleTabId(node.id), node.name] as const),
          ...details.flatMap(([, d]) => (d?.requests ?? []).map((r) => [r.id, r.name] as const)),
          ...entries.map((e) => [e.id, e.name] as const),
        ])
        // A link may name a tab this browser does not have open yet.
        const owners = new Map<string, string | null>([
          ...flatten(nodes).map(({ node }) => [moduleTabId(node.id), node.id] as const),
          ...details.flatMap(([id, d]) => (d?.requests ?? []).map((r) => [r.id, id] as const)),
          ...entries.map((e) => [e.id, null] as const),
        ])
        const linked = new URLSearchParams(window.location.search).get("tab")
        const childNames = new Map<string, string>(
          presets.flatMap((p) => [[childTabId(p.requestId, p.id), p.name] as const]))
        setOpenTabs((prev) => {
          const kept = pruneTabs(prev, names, childNames, owners)
          if (!linked || kept.some((t) => t.id === linked)) return kept
          const childName = childNames.get(linked)
          if (childName !== undefined) {
            // A link to a preset sub tab needs its parent tab as well.
            const parentId = linked.slice(0, linked.indexOf("::"))
            if (!names.has(parentId)) return kept
            const parent = kept.find((t) => t.id === parentId)
              ?? { id: parentId, name: names.get(parentId)!, moduleId: owners.get(parentId) ?? null }
            return [...kept, parent, { id: linked, name: childName, moduleId: parent.moduleId, parentId }]
          }
          return names.has(linked)
            ? [...kept, { id: linked, name: names.get(linked)!, moduleId: owners.get(linked) ?? null }]
            : kept
        })
        setSelected((current) => (current !== null && ids.includes(current) ? current : null))
      }
      loadFailed.current = false
      setLoadFailures(0)
      setLoadFailure(null)
      setLoaded(true)
    } catch (e) {
      loadFailed.current = true
      setLoadFailures((count) => count + 1)
      setLoadFailure({ error: e })
    }
  }, [])

  // A failed load retries on a doubling delay, but only while the failure may
  // heal by itself: a missing request or preset never comes back by waiting.
  const transientFailure = loadFailure !== null && isTransientError(loadFailure.error)
  const recovery = useAutoRetry(loadFailures, () => void load(), { enabled: transientFailure })

  useEffect(() => {
    const id = setTimeout(() => void load(), 0)
    return () => clearTimeout(id)
  }, [load])

  // Another window, a scheduled reimport or an agent may change the workspace.
  // The stream only says that something changed; the tree is re-read, once per burst.
  useEffect(() => {
    let reload: ReturnType<typeof setTimeout> | undefined
    const leave = subscribeDashboardEvents({
      // The backend restarts often in a shared checkout. The stream reconnects
      // by itself; a page whose first load failed retries when it does.
      onOpen: () => {
        void loadTreeState()
        if (!loadFailed.current) return
        // The stream is back: retry now instead of waiting out the backoff.
        setLoadFailures(0)
        void load()
      },
      onApiker: () => {
        clearTimeout(reload)
        reload = setTimeout(() => void load(), 300)
      },
      onApikerTree: () => void loadTreeState(),
    })
    return () => {
      clearTimeout(reload)
      leave()
    }
  }, [load, loadTreeState])

  const sidebarWidth = tree.length > 0 ? savedSidebarWidth : SIDEBAR_WIDTH.initial

  const createModule = async () => {
    if (!newModule.trim()) {
      setError("Enter a module name")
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

  // Curl goes either to the Playground or into a module as a manual request;
  // the dialog warns first when that module has a spec. The module a dialog was
  // opened from is only its starting target.
  const importCurl = async (targetModuleId: string | null, folder: string | null, name: string, command: string) => {
    try {
      if (targetModuleId) await apikerApi.importCurlToModule(targetModuleId, name, command, folder)
      else await apikerApi.importCurl(name, command)
      setError(null)
      setCurlDialogOpen(false)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to import curl")
    }
  }

  // A hand-written endpoint in a module or folder. The dialog warns when the
  // module has a URL source, because the request is not part of that document.
  const createEndpoint = async (method: string, path: string, name: string) => {
    if (!newEndpoint) return
    try {
      await apikerApi.createManualRequest(
        newEndpoint.moduleId, method, path, name.length > 0 ? name : null, newEndpoint.folder)
      setError(null)
      setNewEndpoint(null)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to create endpoint")
    }
  }

  const createScratchFolder = async (path: string) => {
    try {
      setScratchFolders(await apikerApi.createScratchFolder(path))
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to create folder")
    }
  }

  const moveScratchEntry = async (id: string, folder: string) => {
    const target = folder === "" ? null : folder
    // Show the move at once; the reload below settles anything the server changed.
    setScratchpad((prev) => prev.map((e) => (e.id === id ? { ...e, folder: target } : e)))
    try {
      await apikerApi.moveScratchEntry(id, target)
      setScratchFolders(await apikerApi.scratchFolders())
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to move entry")
      void load()
    }
  }

  // A pending retry belongs to the failure the user was looking at: acting on
  // a tab ends it, and Retry is still offered by hand.
  const stopRetrying = () => {
    setLoadFailures(0)
    setLoadFailure(null)
    loadFailed.current = false
  }

  const selectTab = (id: string) => {
    stopRetrying()
    setActiveTabId(id)
  }

  const openTab = (id: string, name: string, moduleId: string | null) => {
    setOpenTabs((prev) => (prev.some((t) => t.id === id) ? prev : [...prev, { id, name, moduleId }]))
    selectTab(id)
    if (moduleId !== null) setSelected(moduleId)
    // On a narrow screen the list is an overlay; picking an endpoint is its job.
    setModulesOpen(false)
  }

  const storedStep = (requestId: string) =>
    Object.values(requestsByModule).flat().find((r) => r.id === requestId)?.steps[0]
    ?? scratchpad.find((e) => e.id === requestId)?.steps[0]
    ?? null

  // The method a tab's badge shows; a module settings or preset sub tab has none.
  const stepMethod = (requestId: string): string | undefined => storedStep(requestId)?.method

  // A manual/detached badge only means something when a spec source can own
  // the module's requests; a source on an ancestor counts, since the module is
  // part of that subtree. Without any source the badge is hidden.
  const moduleHasSpecSource = (moduleId: string): boolean => {
    const seen = new Set<string>()
    for (let at: string | null = moduleId; at !== null && !seen.has(at); at = moduleById[at]?.parentId ?? null) {
      seen.add(at)
      if ((specByModule[at]?.length ?? 0) > 0) return true
    }
    return false
  }

  const storedBody = (requestId: string): string | null => storedStep(requestId)?.body ?? null

  // The tab inputs a preset carries, with the stored body as the fallback for
  // an old preset that saved none. Throws on unreadable preset JSON.
  const inputsFromPreset = (preset: ApikerPreset): RequestInputs => {
    const parsed = JSON.parse(preset.inputs) as Record<string, unknown>
    const stored = parseInputsObject(parsed)
    return {
      ...(stored ?? emptyInputs(storedBody(preset.requestId), storedStep(preset.requestId))),
      body: typeof parsed.body === "string" ? parsed.body : storedBody(preset.requestId) ?? "",
    }
  }

  // An unreadable preset renders as "no server copy" instead of throwing mid-render.
  const tryInputsFromPreset = (preset: ApikerPreset): RequestInputs | null => {
    try {
      return inputsFromPreset(preset)
    } catch {
      return null
    }
  }

  const savePreset = async (requestId: string, name: string) => {
    // The preset keeps what the user is looking at: a sub tab of this request
    // when one is active, otherwise the request's own inputs.
    const active = openTabs.find((t) => t.id === activeTabId)
    const snapshotId = active && (active.id === requestId || active.parentId === requestId)
      ? active.id
      : requestId
    const inputs = inputsByTab[snapshotId] ?? emptyInputs(storedBody(requestId), storedStep(requestId))
    try {
      await presetsApi.save(requestId, name, JSON.stringify(inputs))
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save preset")
    }
  }

  const openPreset = (preset: ApikerPreset) => {
    try {
      const inputs = inputsFromPreset(preset)
      const childId = childTabId(preset.requestId, preset.id)
      // Seed the sub tab once; whatever is edited there afterwards stays.
      setInputsByTab((prev) => (prev[childId] ? prev : { ...prev, [childId]: inputs }))
      setPresetBases((prev) => (prev[childId]
        ? prev
        : { ...prev, [childId]: { inputs: JSON.stringify(inputs), updatedAt: preset.updatedAt } }))
      const request = Object.values(requestsByModule).flat().find((r) => r.id === preset.requestId)
      const scratch = scratchpad.find((e) => e.id === preset.requestId)
      if (request) openTab(request.id, request.name, request.moduleId)
      else if (scratch) openTab(scratch.id, scratch.name, null)
      setOpenTabs((prev) => prev.some((t) => t.id === childId)
        ? prev
        : [...prev, { id: childId, name: preset.name, moduleId: request?.moduleId ?? null, parentId: preset.requestId }])
      selectTab(childId)
    } catch {
      setError("Preset is not readable")
    }
  }

  // Delete is confirmed in a dialog first; afterwards the request tab is the
  // natural place to land.
  const deletePreset = async (preset: ApikerPreset) => {
    try {
      await presetsApi.remove(preset.id)
      closeTab(childTabId(preset.requestId, preset.id))
      setPresetsByRequest((prev) => ({
        ...prev,
        [preset.requestId]: (prev[preset.requestId] ?? []).filter((p) => p.id !== preset.id),
      }))
      if (activeTabId === childTabId(preset.requestId, preset.id)) selectTab(preset.requestId)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to delete preset")
    }
  }

  const openPresetDialog = (mode: "duplicate" | "rename", preset: ApikerPreset) => {
    setPresetDialogFailure(null)
    setPresetDialog({ mode, preset })
  }

  // The dialog's confirm: duplicate copies every saved input under a new name,
  // rename keeps the inputs. A failure stays inside the dialog.
  const confirmPresetDialog = async (name: string) => {
    if (!presetDialog) return
    const { mode, preset } = presetDialog
    setPresetDialogBusy(true)
    try {
      if (mode === "duplicate") {
        const copy = await presetsApi.duplicate(preset.id, name)
        setPresetsByRequest((prev) => ({
          ...prev,
          [preset.requestId]: [...(prev[preset.requestId] ?? []), copy]
            .sort((a, b) => a.createdAt.localeCompare(b.createdAt)),
        }))
        openPreset(copy)
      } else {
        const updated = await presetsApi.rename(preset.id, name)
        setPresetsByRequest((prev) => ({
          ...prev,
          [preset.requestId]: (prev[preset.requestId] ?? []).map((p) => (p.id === preset.id ? updated : p)),
        }))
        // An open preset sub tab follows the new name.
        setOpenTabs((prev) => prev.map((tab) =>
          tab.id === childTabId(preset.requestId, preset.id) ? { ...tab, name: updated.name } : tab))
      }
      setPresetDialog(null)
      setPresetDialogFailure(null)
    } catch (e) {
      setPresetDialogFailure(e instanceof Error ? e.message : "Failed to save the preset")
    } finally {
      setPresetDialogBusy(false)
    }
  }

  // A custom request name lasts until the next spec reimport renames it.
  const renameRequest = async (request: ApikerRequest, name: string) => {
    try {
      await apikerApi.renameRequest(request.id, name)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to rename request")
    }
  }

  const markModuleDirty = useCallback((moduleId: string, dirty: boolean) => {
    setDirtyModules((prev) => {
      if (prev.has(moduleId) === dirty) return prev
      const next = new Set(prev)
      if (dirty) next.add(moduleId)
      else next.delete(moduleId)
      return next
    })
  }, [])

  const requestCloseTab = (id: string) => {
    const tab = openTabs.find((t) => t.id === id)
    if (tab && isModuleTab(id) && tab.moduleId && dirtyModules.has(tab.moduleId)) setClosingTabIds([id])
    else closeTab(id)
  }

  const deleteModule = async (moduleId: string) => {
    const node = flatten(tree).find((entry) => entry.node.id === moduleId)?.node
    const removed = new Set(node ? flatten([node]).map((entry) => entry.node.id) : [moduleId])
    await apikerApi.deleteModule(moduleId)
    closeTabs(new Set(openTabs.filter((t) => t.moduleId && removed.has(t.moduleId)).map((t) => t.id)))
    for (const id of removed) markModuleDirty(id, false)
    if (selected && removed.has(selected)) setSelected(null)
    await load()
  }

  const confirmDelete = async () => {
    if (!deleting) return
    const target = deleting
    try {
      if (target.kind === "request") await apikerApi.deleteRequest(target.id)
      else await apikerApi.deleteScratchEntry(target.id)
      setDeleting(null)
      // Its tab and preset sub tabs have nothing left to show.
      closeTabs(new Set([target.id]))
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to delete")
    }
  }

  const closeTabs = (ids: ReadonlySet<string>) => {
    stopRetrying()
    // Closing a request closes its preset sub tabs with it.
    const all = new Set(ids)
    for (const tab of openTabs) if (tab.parentId && all.has(tab.parentId)) all.add(tab.id)
    for (const tab of openTabs) {
      if (!all.has(tab.id)) continue
      if (tab.moduleId && isModuleTab(tab.id)) markModuleDirty(tab.moduleId, false)
      setInputsByTab((prev) => without(prev, tab.id))
      setResultByTab((prev) => without(prev, tab.id))
    }
    setOpenTabs((prev) => prev.filter((t) => !all.has(t.id)))
    if (activeTab && all.has(activeTab.id)) setActiveTabId(fallbackTabId(openTabs, all, activeTab))
  }

  const closeTab = (id: string) => closeTabs(new Set([id]))

  // The tab strip's bulk closes: clean tabs go at once, while dirty module tabs
  // go through the same discard confirmation, asked once for all of them.
  const closeMany = (ids: string[]) => {
    const dirty = ids.filter((id) => {
      const tab = openTabs.find((t) => t.id === id)
      return tab !== undefined && isModuleTab(id) && tab.moduleId !== null && dirtyModules.has(tab.moduleId)
    })
    const clean = ids.filter((id) => !dirty.includes(id))
    if (clean.length > 0) closeTabs(new Set(clean))
    if (dirty.length > 0) setClosingTabIds(dirty)
  }

  // A reimport may close the active tab; fall back to the last one still open.
  const activeTab = loaded
    ? (openTabs.find((t) => t.id === activeTabId) ?? openTabs.at(-1) ?? null)
    : null
  // A preset sub tab shows the request it belongs to: the panel, the run and
  // the environment resolve from that root, while inputs stay per tab.
  const rootTab = activeTab?.parentId
    ? (openTabs.find((t) => t.id === activeTab.parentId) ?? activeTab)
    : activeTab

  // The selector follows what Run would hit: the open endpoint's module, or the
  // selected module while nothing is open. Scratchpad entries have no module.
  const environmentModuleId = activeTab ? activeTab.moduleId : selected
  const environmentOptions = environmentModuleId
    ? availableEnvironments(environmentModuleId, moduleById, environmentsByModule)
    : []
  const defaultEnvironment = environmentModuleId
    ? effectiveEnvironment(environmentModuleId, moduleById, environmentsByModule)
    : null
  const chosenEnvironment = chosenForModule(environmentChoices, lastChosenEnvironment, environmentModuleId)
  const chosenMatch = chosenEnvironment ? findEnvironment(environmentOptions, chosenEnvironment) : undefined
  const runEnvironment = chosenMatch ?? defaultEnvironment

  const chooseEnvironment = (name: string) => {
    setLastChosenEnvironment(name)
    savePageParam("apiker", "environment", name)
    if (environmentModuleId) {
      const next = rememberChoice(environmentChoices, environmentModuleId, name)
      setEnvironmentChoices(next)
      savePageParam("apiker", "environment-by-module", JSON.stringify(next))
    }
  }

  const activeStep = rootTab?.moduleId
    ? requestsByModule[rootTab.moduleId]?.find((r) => r.id === rootTab.id)?.steps[0]
    : scratchpad.find((e) => e.id === rootTab?.id)?.steps[0]
  const activeRequest = rootTab?.moduleId
    ? requestsByModule[rootTab.moduleId]?.find((r) => r.id === rootTab.id)
    : undefined
  // The source this request was generated from, if any.
  const activeSource = activeRequest?.specSourceId
    ? specByModule[activeRequest.moduleId]?.find((s) => s.id === activeRequest.specSourceId)
    : undefined
  // A URL-sourced spec refreshes on a schedule and would overwrite a hand
  // edit, so only manual requests, file-sourced spec items and Playground
  // entries may edit their stored path. The server enforces the same rule.
  const pathEditable = !rootTab?.moduleId
    || (activeRequest !== undefined && (activeRequest.source !== "openapi" || activeSource?.kind === "file"))
  // The notice's two actions: detaching frees the request from the source,
  // reverting restores what the source last declared.
  const detachActiveRequest = async () => {
    if (!activeRequest) return
    await apikerApi.detachRequest(activeRequest.id)
    await load()
  }
  const revertActiveRequest = async () => {
    if (!activeRequest) return
    await apikerApi.revertRequest(activeRequest.id)
    await load()
  }
  // Duplicating a generated item always detaches the copy, but only a
  // URL-sourced spec would have kept updating the original unattended -- that
  // is the loss the confirmation names.
  const duplicateNeedsConfirm = activeRequest !== undefined
    && activeRequest.source === "openapi"
    && activeSource?.kind === "url"
  // The preset whose sub tab is open, if any: its edited inputs autosave back
  // into the preset (the tab promise is inputs.json; the preset itself was
  // only written on create/rename before this).
  const activePreset = activeTab?.parentId
    ? (presetsByRequest[activeTab.parentId] ?? []).find((preset) => childTabId(preset.requestId, preset.id) === activeTab.id) ?? null
    : null
  // What this tab last agreed on with the server; an empty version means it
  // must be reviewed before writing (the server copy changed under it).
  const activePresetBase = activeTab ? presetBases[activeTab.id] : undefined
  const activePresetServerInputs = activePreset === null ? null : tryInputsFromPreset(activePreset)
  const activePresetLocal = activeTab ? inputsByTab[activeTab.id] : undefined
  const activePresetLocalJson = activePresetLocal === undefined ? null : JSON.stringify(activePresetLocal)
  const activePresetServerJson = activePresetServerInputs === null ? null : JSON.stringify(activePresetServerInputs)
  // A restored tab has no version to trust: equal to the server it is clean,
  // different it waits for a person instead of overwriting the server.
  const presetNeedsReview = activePreset !== null && activePresetLocalJson !== null && (
    (activePresetBase !== undefined && activePresetBase.updatedAt === "")
    || (activePresetBase === undefined && activePresetServerJson !== null && activePresetLocalJson !== activePresetServerJson))
  const presetClean = activePreset !== null && !presetNeedsReview && (
    activePresetBase !== undefined
      ? activePresetLocalJson === activePresetBase.inputs
      : activePresetLocalJson === null || activePresetLocalJson === activePresetServerJson)
  const presetDirty = activePreset !== null && !presetNeedsReview && !presetClean

  // A clean preset tab shows the server copy, so a change saved elsewhere (an
  // agent, another dashboard) appears without writing anything back.
  const activeInputs = activeTab
    ? (activePreset !== null && presetClean && activePresetServerInputs !== null
      ? activePresetServerInputs
      : tabInputs(inputsByTab, activeTab.id, activeStep))
    : null

  const presetAutosave = usePresetAutosave({
    presetId: activePreset?.id ?? null,
    inputs: activeInputs,
    hydrated: inputsHydrated,
    dirty: presetDirty,
    isConflict: (error) => error instanceof ApiError && error.status === 409,
    save: async (id, inputs) => {
      const payload = JSON.stringify(inputs ?? {})
      const tabId = activeTab?.id
      try {
        const saved = await presetsApi.saveInputs(id, payload, activePresetBase?.updatedAt || undefined)
        if (tabId) setPresetBases((prev) => ({ ...prev, [tabId]: { inputs: payload, updatedAt: saved.updatedAt } }))
      } catch (error) {
        // The server copy is newer: hold the tab for a person's decision and
        // refresh what the server holds so both choices name the same version.
        if (error instanceof ApiError && error.status === 409 && tabId) {
          setPresetBases((prev) => ({ ...prev, [tabId]: { inputs: prev[tabId]?.inputs ?? payload, updatedAt: "" } }))
          void load()
        }
        throw error
      }
    },
  })

  // The person's answer to "the preset changed elsewhere": take the server copy,
  // or keep the tab's and write it over the current version.
  const takeServerPreset = () => {
    if (!activePreset || !activeTab) return
    const inputs = tryInputsFromPreset(activePreset)
    if (inputs === null) {
      setError("Preset is not readable")
      return
    }
    setInputsByTab((prev) => ({ ...prev, [activeTab.id]: inputs }))
    setPresetBases((prev) => ({ ...prev, [activeTab.id]: { inputs: JSON.stringify(inputs), updatedAt: activePreset.updatedAt } }))
  }

  const keepMinePreset = async () => {
    if (!activePreset || !activeTab) return
    const payload = JSON.stringify(inputsByTab[activeTab.id] ?? {})
    try {
      const saved = await presetsApi.saveInputs(activePreset.id, payload, activePreset.updatedAt)
      setPresetBases((prev) => ({ ...prev, [activeTab.id]: { inputs: payload, updatedAt: saved.updatedAt } }))
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save preset")
    }
  }

  const duplicateRequest = async () => {
    if (!activeTab || !rootTab) return
    try {
      if (rootTab.moduleId === null) await duplicateApi.scratchEntry(rootTab.id)
      else await duplicateApi.moduleRequest(rootTab.id)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to duplicate request")
    }
  }

  const requestDuplicate = () => {
    if (duplicateNeedsConfirm) {
      setPresetName("")
      setConfirmingDuplicate(true)
    } else void duplicateRequest()
  }

  const createPresetInstead = () => {
    const name = presetName.trim()
    if (!name || !rootTab) return
    setConfirmingDuplicate(false)
    setPresetName("")
    void savePreset(rootTab.id, name)
  }

  const saveRequestPath = async (pathOrUrl: string, method: string) => {
    if (!rootTab) return
    try {
      if (rootTab.moduleId === null) await apikerApi.updateScratchPath(rootTab.id, pathOrUrl, method)
      else await apikerApi.updateRequestPath(rootTab.id, pathOrUrl, method)
      await load()
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to save the path")
    }
  }
  const send = async () => {
    if (!activeTab || !rootTab || !activeStep || !activeInputs) return
    const id = activeTab.id
    const values = buildRun(activeStep.pathOrUrl, activeInputs, showsBody(activeStep), activeStep.body)
    // The Curl tab follows this send: the server resolves the same values the
    // run gets. A failed preview must not block the run.
    try {
      const preview = await apikerApi.curlPreview(rootTab.id, values, chosenMatch?.environment.name ?? null)
      setCurlByTab((prev) => ({ ...prev, [rootTab.id]: preview.curl }))
    } catch (e) {
      console.warn("Could not build the curl preview", e)
    }
    setSendingTabs((prev) => new Set(prev).add(id))
    setResultByTab((prev) => without(prev, id))
    let outcome: ApikerRunResult
    try {
      // Only a name this module really has is sent: the server would otherwise
      // fall back to the default without saying so.
      outcome = await apikerApi.run(rootTab.id, values, chosenMatch?.environment.name ?? null)
    } catch (e) {
      outcome = {
        ok: false, statusCode: 0, reasonPhrase: "", headers: {}, body: null, isBinary: false,
        bodyTruncated: false, timedOut: false, durationMs: 0,
        error: e instanceof Error ? e.message : "Failed to run request",
      }
    }
    setResultByTab((prev) => ({ ...prev, [id]: outcome }))
    setSendingTabs((prev) => {
      const next = new Set(prev)
      next.delete(id)
      return next
    })
  }

  // Named in the delete confirmation: a request takes its presets with it.
  const deletingPresetCount = deleting ? (presetsByRequest[deleting.id]?.length ?? 0) : 0

  // What the failed load means, in the panel: a gone request/preset is final,
  // a network or server fault is retried (up to the limit), anything else is
  // reported as it is.
  const notFoundFailure = loadFailure !== null && loadFailure.error instanceof ApiError
    && (loadFailure.error.status === 404 || loadFailure.error.code === "not_found")
  const permanentFailure = loadFailure !== null && !transientFailure
  const failureText = loadFailure === null
    ? null
    : notFoundFailure
      ? "This request or preset no longer exists (it may have been deleted or replaced by a spec reimport)."
      : transientFailure
        ? recovery.exhausted
          ? `Automatic retries stopped after ${RETRY_MAX_ATTEMPTS} attempts.`
          : `Retrying automatically (attempt ${recovery.attempt} of ${RETRY_MAX_ATTEMPTS})…`
        : loadFailure.error instanceof Error
          ? loadFailure.error.message
          : "The load failed and will not heal by retrying."

  // Leaving a gone tab behind: close it and, on a narrow screen, bring the
  // module list back so another endpoint can be picked.
  const pickAnother = () => {
    if (activeTab) closeTab(activeTab.id)
    if (!isWide) setModulesOpen(true)
  }

  return (
    <>
      <DashboardHeader label="Apiker">
        {(agentRequests.waiting > 0 || agentRequests.allowances > 0) && (
          <Button
            variant="outline"
            className="relative cursor-pointer gap-2"
            onClick={agentRequests.show}
          >
            <ShieldQuestion aria-hidden="true" />
            Agent requests
            {agentRequests.waiting > 0 && (
              <span className="rounded-full bg-destructive px-1.5 text-xs text-white tabular-nums">{agentRequests.waiting}</span>
            )}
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
      <div
        className="grid gap-4 p-4 xl:grid-cols-[min(var(--apiker-sidebar),50vw)_minmax(0,1fr)]"
        // The saved width waits for the tree, so the first render matches the server's.
        style={{ "--apiker-sidebar": `${sidebarWidth}px` } as CSSProperties}
      >
        {/* Wide screens keep the list beside the request; narrow ones open it as
            an overlay from the Modules button, the way the Databases page does. */}
        {(isWide || modulesOpen) && (
        <div
          className={isWide ? "relative flex min-w-0 flex-col xl:sticky xl:top-4 xl:self-start" : "fixed inset-0 z-50"}
          role={isWide ? undefined : "dialog"}
          aria-modal={isWide ? undefined : true}
          aria-label={isWide ? undefined : "Modules"}
        >
          {!isWide && (
            <button
              type="button"
              className="absolute inset-0 cursor-pointer bg-black/50"
              onClick={() => setModulesOpen(false)}
              aria-label="Close modules"
            />
          )}
          <div
            className={isWide
              ? "relative flex min-w-0 flex-1 flex-col"
              : "relative z-10 h-full w-96 max-w-[90vw] overflow-hidden border-r bg-background p-3 shadow-xl"}
          >
          {isWide && (
            <SidebarResizer
              width={sidebarWidth}
              onResize={setSidebarWidth}
              onCommit={(width) => savePageParam("apiker", "sidebar-width",
                width === SIDEBAR_WIDTH.initial ? null : String(width))}
            />
          )}
          {/* A fixed height, not max-height: with every module collapsed the
              list is short, and a card that shrank with it made the panel jump
              and left the rest of the column empty. The body scrolls instead. */}
          <Card className={isWide ? "h-[calc(100svh-6rem)]" : "h-full"}>
            <CardHeader>
              <CardTitle className="flex items-center gap-2"><Send className="size-4" /> Modules</CardTitle>
              <CardDescription className="col-span-full">Pick an endpoint to open it as a tab.</CardDescription>
              <CardAction className="row-span-1">
                <DropdownMenu>
                  <DropdownMenuTrigger
                    render={<Button variant="outline" size="icon-sm" className="cursor-pointer" />}
                    title="Module actions"
                    aria-label="Module actions"
                  >
                    <Menu aria-hidden="true" />
                  </DropdownMenuTrigger>
                  <DropdownMenuContent align="end" className="w-40">
                    <DropdownMenuItem
                      className="cursor-pointer"
                      onClick={() => { setError(null); setNewModuleParent(null); setModuleDialogOpen(true) }}
                    >
                      <FolderPlus aria-hidden="true" />
                      New module
                    </DropdownMenuItem>
                    <DropdownMenuItem
                      className="cursor-pointer"
                      onClick={() => { setError(null); setCurlInitialModule(null); setCurlInitialFolder(null); setCurlDialogOpen(true) }}
                    >
                      <Terminal aria-hidden="true" />
                      Import curl
                    </DropdownMenuItem>
                  </DropdownMenuContent>
                </DropdownMenu>
              </CardAction>
            </CardHeader>
            <CardContent className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
              <ScratchpadTree
                entries={scratchpad}
                folders={scratchFolders}
                collapsed={treeState.scratchCollapsed}
                onSetCollapsed={(next) => void setScratchCollapsed(next)}
                open={scratchOpen}
                onSetFolderOpen={(path, open) => void setScratchFolderOpen(path, open)}
                onSelect={() => setSelected(null)}
                onOpen={(entry) => openTab(entry.id, entry.name, null)}
                onCreateFolder={(path) => void createScratchFolder(path)}
                onMove={(id, folder) => void moveScratchEntry(id, folder)}
                onDeleteEntry={(entry) => setDeleting({ kind: "entry", id: entry.id, name: entry.name })}
                presetsByRequest={presetsByRequest}
                runningIds={sendingTabs}
                onSavePreset={(requestId, name) => void savePreset(requestId, name)}
                onOpenPreset={openPreset}
                onDeletePreset={(preset) => setPresetToDelete(preset)}
                onRenamePreset={(preset) => openPresetDialog("rename", preset)}
                onDuplicatePreset={(preset) => openPresetDialog("duplicate", preset)}
              />
              {flatten(tree, collapsedModules).map(({ node, depth }) => {
                const requests = requestsByModule[node.id] ?? []
                const collapsible = node.children.length > 0 || requests.length > 0
                const collapsed = collapsedModules.has(node.id)
                const Chevron = collapsed ? ChevronRight : ChevronDown
                const importFailed = Boolean(specByModule[node.id]?.some((s) => s.lastError))
                return (
                  <div key={node.id} className="flex flex-col gap-1">
                    <div className="group/module flex shrink-0 items-center gap-0.5" style={{ paddingLeft: depth * 16 }}>
                      <Button
                        variant={selected === node.id ? "secondary" : "ghost"}
                        size="sm"
                        className={`min-w-0 flex-1 cursor-pointer justify-start gap-1.5 px-1.5 font-normal ${selected === node.id ? "" : TREE_ROW}`}
                        aria-current={selected === node.id ? "true" : undefined}
                        aria-expanded={collapsible ? !collapsed : undefined}
                        title={node.name}
                        onClick={() => {
                          setSelected(node.id)
                          if (collapsible) toggleModule(node.id)
                        }}
                      >
                        {/* Rows without children keep the arrow's space so names line up. */}
                        {collapsible
                          ? <Chevron className="size-3.5" aria-hidden="true" />
                          : <span className="size-3.5 shrink-0" aria-hidden="true" />}
                        <span className="truncate">{moduleTreeLabel(node)}</span>
                      </Button>
                      {/* Shown for the selected row and on hover or focus; always on touch,
                          and while the last import has failed so the dot stays visible. */}
                      <ModuleRowActions
                        moduleName={node.name}
                        importFailed={importFailed}
                        className={
                          selected === node.id || importFailed
                            ? ""
                            : "opacity-0 group-hover/module:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
                        }
                        onCreateChild={() => {
                          setSelected(node.id)
                          setError(null)
                          setNewModuleParent(node.id)
                          setModuleDialogOpen(true)
                        }}
                        onImportCurl={() => {
                          setSelected(node.id)
                          setError(null)
                          setCurlInitialModule(node.id)
                          setCurlInitialFolder(null)
                          setCurlDialogOpen(true)
                        }}
                        onCreateEndpoint={() => {
                          setSelected(node.id)
                          setError(null)
                          setNewEndpoint({ moduleId: node.id, folder: null })
                        }}
                        // A child would sit one level deeper than this row.
                        canCreateChild={canNestUnder(depth)}
                        onOpenSettings={() => openTab(moduleTabId(node.id), node.name, node.id)}
                      />
                    </div>
                    {!collapsed && (
                      <RequestTree
                        moduleId={node.id}
                        requests={requests}
                        indent={depth * 16 + 28}
                        openFolders={openFolders}
                        onToggle={toggleFolder}
                        onOpen={(req) => openTab(req.id, req.name, node.id)}
                        onDeleteRequest={(request) => setDeleting({ kind: "request", id: request.id, name: request.name })}
                        onRenameRequest={(request, name) => void renameRequest(request, name)}
                        presetsByRequest={presetsByRequest}
                        runningIds={sendingTabs}
                        onSavePreset={(requestId, name) => void savePreset(requestId, name)}
                        onOpenPreset={openPreset}
                        onDeletePreset={(preset) => setPresetToDelete(preset)}
                        onRenamePreset={(preset) => openPresetDialog("rename", preset)}
                        onDuplicatePreset={(preset) => openPresetDialog("duplicate", preset)}
                        onCreateEndpoint={(folder) => {
                          setSelected(node.id)
                          setError(null)
                          setNewEndpoint({ moduleId: node.id, folder })
                        }}
                        onImportCurl={(folder) => {
                          setSelected(node.id)
                          setError(null)
                          setCurlInitialModule(node.id)
                          setCurlInitialFolder(folder)
                          setCurlDialogOpen(true)
                        }}
                        urlSourceActive={specByModule[node.id]?.some((s) => s.kind === "url") ?? false}
                        hasSpecSource={moduleHasSpecSource(node.id)}
                      />
                    )}
                  </div>
                )
              })}
            </CardContent>
          </Card>
          </div>
        </div>
        )}

        <div className="flex min-w-0 flex-col gap-4">
          {!isWide && (
            <div className="flex shrink-0 items-center">
              <Button
                variant="outline"
                size="sm"
                className="cursor-pointer gap-1.5"
                aria-expanded={modulesOpen}
                onClick={() => setModulesOpen((open) => !open)}
                title={modulesOpen ? "Hide modules" : "Show modules"}
              >
                <List className="size-4" aria-hidden="true" />
                Modules
              </Button>
            </div>
          )}
          {error && !moduleDialogOpen && !curlDialogOpen && (
            <p className="text-sm text-destructive">{error}</p>
          )}
          {failureText !== null && !moduleDialogOpen && !curlDialogOpen && (
            <div className="flex flex-wrap items-center gap-2 text-sm" role="status">
              <span className={permanentFailure ? "text-destructive" : "text-muted-foreground"}>
                {failureText}
              </span>
              {notFoundFailure && activeTab && (
                <>
                  <Button
                    size="sm"
                    variant="outline"
                    className="cursor-pointer"
                    onClick={() => closeTab(activeTab.id)}
                  >
                    Close tab
                  </Button>
                  <Button size="sm" variant="ghost" className="cursor-pointer" onClick={pickAnother}>
                    Pick another
                  </Button>
                </>
              )}
              <Button size="sm" variant="outline" className="cursor-pointer" onClick={recovery.retryNow}>
                Retry now
              </Button>
            </div>
          )}

          {!activeTab && (
            <p className="text-sm text-muted-foreground">No endpoint open. Pick one from the list.</p>
          )}

          {activeTab && rootTab && (
            <Tabs value={rootTab.id} onValueChange={(value) => selectTab(String(value))}>
              <EndpointTabList
                tabs={openTabs.filter((t) => !t.parentId).map((t) => ({ ...t, method: stepMethod(t.id) }))}
                activeId={rootTab.id}
                runningIds={sendingTabs}
                onClose={requestCloseTab}
                onContextMenu={(event, id) => {
                  event.preventDefault()
                  setTabMenu({ x: event.clientX, y: event.clientY, tabId: id })
                }}
              />
              {openTabs.map((tab) => {
                // A preset sub tab lives inside its parent's content, not here.
                if (tab.parentId) return null
                const owner = isModuleTab(tab.id) && tab.moduleId ? moduleById[tab.moduleId] : undefined
                if (!owner) return null
                const subtree = flatten(tree).find((entry) => entry.node.id === owner.id)?.node
                const ids = subtree ? flatten([subtree]).map((entry) => entry.node.id) : [owner.id]
                const effective = effectiveEnvironment(owner.id, moduleById, environmentsByModule)
                return (
                  // Kept mounted so unsaved edits survive a visit to another tab.
                  <TabsContent key={tab.id} value={tab.id} keepMounted className="mt-2">
                    <ModuleSettings
                      module={owner}
                      initialSection={tab.section}
                      onSectionChange={(section) => setOpenTabs((prev) =>
                        prev.map((t) => (t.id === tab.id ? { ...t, section } : t)))}
                      tree={tree}
                      childCount={ids.length - 1}
                      endpointCount={ids.reduce((sum, id) => sum + (requestsByModule[id]?.length ?? 0), 0)}
                      specs={specByModule[owner.id] ?? []}
                      inherited={inheritedHeaders(owner.id, moduleById, owner.headers ?? [])}
                      environments={environmentsByModule[owner.id] ?? []}
                      effective={effective}
                      inheritedFrom={effective && effective.ownerId !== owner.id
                        ? (moduleById[effective.ownerId]?.name ?? effective.ownerId)
                        : null}
                      onChanged={load}
                      onDelete={() => deleteModule(owner.id)}
                      onDirtyChange={markModuleDirty}
                    />
                  </TabsContent>
                )
              })}
              {!isModuleTab(rootTab.id) && (
              <TabsContent value={rootTab.id} className="mt-2 flex flex-col gap-4">
                <PresetTabRow
                  subTabs={openTabs.filter((t) => t.parentId === rootTab.id)}
                  activeId={activeTab.parentId === rootTab.id ? activeTab.id : null}
                  runningIds={sendingTabs}
                  requestRunning={sendingTabs.has(rootTab.id)}
                  onSelect={(childId) => selectTab(childId ?? rootTab.id)}
                  onClose={closeTab}
                />
                {activePreset && (
                  <p role="status" className="flex items-center gap-2 text-xs text-muted-foreground">
                    {presetAutosave.state === "saving" && "Saving preset…"}
                    {presetAutosave.state === "saved" && "Preset saved."}
                    {presetNeedsReview && (
                      <>
                        <span className="text-destructive">This preset changed elsewhere.</span>
                        <Button type="button" variant="link" className="h-auto cursor-pointer p-0 text-xs" onClick={takeServerPreset}>
                          Use the server version
                        </Button>
                        <Button type="button" variant="link" className="h-auto cursor-pointer p-0 text-xs" onClick={() => void keepMinePreset()}>
                          Keep mine
                        </Button>
                      </>
                    )}
                    {presetAutosave.state === "error" && (
                      <>
                        <span className="text-destructive">Could not save the preset.</span>
                        <Button type="button" variant="link" className="h-auto cursor-pointer p-0 text-xs" onClick={presetAutosave.retry}>
                          Retry
                        </Button>
                      </>
                    )}
                  </p>
                )}
                {inputsSaveFailure && (
                  <p role="alert" className="flex items-center gap-2 text-xs text-destructive">
                    Tab inputs not saved: {inputsSaveFailure}
                    <Button
                      type="button"
                      variant="link"
                      className="h-auto cursor-pointer p-0 text-xs"
                      onClick={() => {
                        const payload = serializeInputs(
                          pruneInputs(inputsByTab, new Set(openTabs.map((t) => t.id)))) ?? "{}"
                        void apikerApi.saveInputs(payload)
                          .then(() => setInputsSaveFailure(null))
                          .catch((e: unknown) =>
                            setInputsSaveFailure(e instanceof Error ? e.message : "Could not save the tab inputs"))
                      }}
                    >
                      Retry
                    </Button>
                  </p>
                )}
                {isTrackedByUrlSource(activeRequest, activeSource) && (
                  <SourceTrackingNotice
                    dirty={activeStep !== undefined && activeTab !== null
                      && hasLocalEdits(inputsByTab[activeTab.id], emptyInputs(activeStep.body, activeStep))}
                    onDetach={detachActiveRequest}
                    onRevert={revertActiveRequest}
                  />
                )}
                {activeStep && activeInputs ? (
                  <RequestPanel
                    caption={`${rootTab.moduleId
                      ? (flatten(tree).find(({ node }) => node.id === rootTab.moduleId)?.node.name ?? rootTab.moduleId)
                      : "Playground"} · ${rootTab.name}`}
                    step={activeStep}
                    environment={rootTab.moduleId ? runEnvironment?.environment : undefined}
                    inputs={activeInputs}
                    onDuplicate={() => requestDuplicate()}
                    sending={sendingTabs.has(activeTab.id)}
                    onChange={(next) => setInputsByTab((prev) => ({ ...prev, [activeTab.id]: next }))}
                    onSend={() => void send()}
                    onPathSave={pathEditable ? (path, method) => void saveRequestPath(path, method) : undefined}
                    queryInPath={queryInPath}
                    onQueryInPathChange={(setting) => void changeQueryInPath(setting)}
                  />
                ) : (
                  <p className="text-sm text-muted-foreground">Loading this endpoint.</p>
                )}
                {resultByTab[activeTab.id] && (
                  <ResponsePanel
                    key={activeTab.id}
                    result={resultByTab[activeTab.id]}
                    curl={curlByTab[rootTab.id]}
                  />
                )}
              </TabsContent>
              )}
            </Tabs>
          )}
        </div>
      </div>

      <Dialog open={moduleDialogOpen} onOpenChange={setModuleDialogOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>New module</DialogTitle>
            <DialogDescription>
              A new module is a root unless you choose a parent.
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
              options={flatten(tree)
                .filter(({ depth }) => canNestUnder(depth))
                .map(({ node, depth }) => ({ id: node.id, name: node.name, depth }))}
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

      {curlDialogOpen && (
        <ImportCurlDialog
          modules={flatten(tree).map(({ node, depth }) => ({
            id: node.id,
            name: node.name,
            depth,
            hasSpec: (specByModule[node.id]?.length ?? 0) > 0,
          }))}
          initialModuleId={curlInitialModule}
          initialFolder={curlInitialFolder}
          failure={error}
          onImport={importCurl}
          onClose={() => { setCurlDialogOpen(false); setCurlInitialModule(null); setCurlInitialFolder(null); setError(null) }}
        />
      )}

      {newEndpoint && (
        <NewEndpointDialog
          moduleName={flatten(tree).find(({ node }) => node.id === newEndpoint.moduleId)?.node.name ?? newEndpoint.moduleId}
          folder={newEndpoint.folder}
          urlSourceActive={specByModule[newEndpoint.moduleId]?.some((s) => s.kind === "url") ?? false}
          failure={error}
          onCreate={createEndpoint}
          onClose={() => { setNewEndpoint(null); setError(null) }}
        />
      )}

      <AlertDialog open={closingTabIds !== null} onOpenChange={(open) => { if (!open) setClosingTabIds(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Discard unsaved changes?</AlertDialogTitle>
            <AlertDialogDescription>
              {(closingTabIds?.length ?? 0) === 1
                ? "This module tab has edits that have not been saved."
                : `${closingTabIds?.length ?? 0} module tabs have edits that have not been saved.`}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer">Keep editing</AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer"
              onClick={() => {
                if (closingTabIds) closeTabs(new Set(closingTabIds))
                setClosingTabIds(null)
              }}
            >
              Discard
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {tabMenu && (
        <TabContextMenu
          menu={tabMenu}
          onCloseTab={() => requestCloseTab(tabMenu.tabId)}
          onCloseOtherTabs={() => closeMany(
            openTabs.filter((t) => !t.parentId && t.id !== tabMenu.tabId).map((t) => t.id))}
          onCloseTabsToTheRight={() => {
            const strip = openTabs.filter((t) => !t.parentId)
            const at = strip.findIndex((t) => t.id === tabMenu.tabId)
            closeMany(strip.slice(at + 1).map((t) => t.id))
          }}
          onCloseAllTabs={() => closeMany(openTabs.filter((t) => !t.parentId).map((t) => t.id))}
          onClose={() => setTabMenu(null)}
        />
      )}

      <AlertDialog
        open={confirmingDuplicate}
        onOpenChange={(open) => { if (!open) setConfirmingDuplicate(false) }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Duplicate {rootTab?.name}?</AlertDialogTitle>
            <AlertDialogDescription className="text-foreground">
              <span className="font-medium">Create preset</span> (recommended): stays a child
              of this request, keeps it in sync with the spec, and saves the current inputs.
            </AlertDialogDescription>
            <p className="text-sm text-foreground">
              <span className="font-medium">Duplicate</span>: makes a separate
              manual request that reimports and scheduled refreshes never update.
            </p>
          </AlertDialogHeader>
          <div className="grid gap-1.5">
            <Label htmlFor="apiker-duplicate-preset-name" className="text-xs font-normal text-muted-foreground">
              Preset name
            </Label>
            <Input
              id="apiker-duplicate-preset-name"
              value={presetName}
              placeholder="Preset name"
              onChange={(e) => setPresetName(e.target.value)}
              onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); createPresetInstead() } }}
            />
          </div>
          <AlertDialogFooter>
            <AlertDialogCancel className="cursor-pointer">Cancel</AlertDialogCancel>
            <Button
              type="button"
              variant="outline"
              className="cursor-pointer"
              onClick={() => { setConfirmingDuplicate(false); void duplicateRequest() }}
            >
              Duplicate
            </Button>
            <AlertDialogAction
              className="cursor-pointer"
              disabled={presetName.trim().length === 0}
              onClick={createPresetInstead}
            >
              Create preset
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={deleting !== null} onOpenChange={(open) => { if (!open) setDeleting(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              Delete {deleting?.kind === "entry" ? "Playground entry" : "request"} &quot;{deleting?.name}&quot;?
            </AlertDialogTitle>
            <AlertDialogDescription>
              Its {deletingPresetCount} saved {deletingPresetCount === 1 ? "preset is" : "presets are"} removed too.
              A request generated from a spec comes back on the next reimport.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            {/* Cancel is focused, so Enter can never confirm the destructive action. */}
            <AlertDialogCancel autoFocus className="cursor-pointer">Cancel</AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer bg-destructive text-white hover:bg-destructive/90"
              onClick={() => void confirmDelete()}
            >
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={presetToDelete !== null} onOpenChange={(open) => { if (!open) setPresetToDelete(null) }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete preset &quot;{presetToDelete?.name}&quot;?</AlertDialogTitle>
            <AlertDialogDescription>
              The preset&apos;s saved inputs are removed. The request itself stays.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            {/* Cancel is focused, so Enter can never confirm the destructive action. */}
            <AlertDialogCancel autoFocus className="cursor-pointer">Cancel</AlertDialogCancel>
            <AlertDialogAction
              className="cursor-pointer bg-destructive text-white hover:bg-destructive/90"
              onClick={() => {
                const target = presetToDelete
                setPresetToDelete(null)
                if (target) void deletePreset(target)
              }}
            >
              Delete preset
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {presetDialog && (
        <PresetNameDialog
          mode={presetDialog.mode}
          sourceName={presetDialog.preset.name}
          initialName={presetDialog.mode === "duplicate"
            ? copyNameFor(presetDialog.preset.name, (presetsByRequest[presetDialog.preset.requestId] ?? []).map((p) => p.name))
            : presetDialog.preset.name}
          takenNames={(presetsByRequest[presetDialog.preset.requestId] ?? [])
            .filter((preset) => preset.id !== presetDialog.preset.id)
            .map((preset) => preset.name)}
          busy={presetDialogBusy}
          failure={presetDialogFailure}
          onCancel={() => { setPresetDialog(null); setPresetDialogFailure(null) }}
          onConfirm={(name) => void confirmPresetDialog(name)}
        />
      )}
    </>
  )
}
