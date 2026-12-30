import { act, fireEvent, render, screen, waitFor } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import type { DashboardEventListener } from "@/hooks/dashboard-events"

import { Apiker } from "./Apiker"

const mocks = vi.hoisted(() => ({
  tree: vi.fn(),
  treeState: vi.fn(),
  setTreeNode: vi.fn(),
  scratchpad: vi.fn(),
  scratchFolders: vi.fn(),
  config: vi.fn(),
  moduleDetail: vi.fn(),
  presetsAll: vi.fn(),
  listener: { current: null as DashboardEventListener | null },
}))

vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: vi.fn(), push: vi.fn() }),
  usePathname: () => "/dashboard/apiker",
  useSearchParams: () => new URLSearchParams(),
}))

vi.mock("@/hooks/dashboard-events", () => ({
  subscribeDashboardEvents: (listener: DashboardEventListener) => {
    mocks.listener.current = listener
    return () => {}
  },
}))

vi.mock("./apiker-client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("./apiker-client")>()
  return {
    ...actual,
    apikerApi: {
      ...actual.apikerApi,
      tree: mocks.tree,
      treeState: mocks.treeState,
      setTreeNode: mocks.setTreeNode,
      scratchpad: mocks.scratchpad,
      scratchFolders: mocks.scratchFolders,
      config: mocks.config,
      moduleDetail: mocks.moduleDetail,
    },
    presetsApi: { ...actual.presetsApi, all: mocks.presetsAll },
  }
})

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: () => null,
}))

vi.mock("@/hooks/use-media-query", () => ({
  useMediaQuery: () => true,
}))

vi.mock("./CodeEditor", () => ({
  CodeEditor: () => null,
}))

const parent = {
  id: "m1",
  name: "Orders",
  parentId: null,
  children: [{ id: "m2", name: "Child", parentId: "m1", children: [] }],
}

const detail = (id: string, name: string) => ({
  module: { id, name, parentId: null, description: null, updatedAt: "2026-12-01T00:00:00Z", headers: [] },
  requests: [],
  environments: [],
  specSources: [],
})

describe("Apiker tree position", () => {
  beforeEach(() => {
    vi.clearAllMocks()
    mocks.tree.mockResolvedValue([parent])
    mocks.treeState.mockResolvedValue({ collapsedModules: [], openFolders: [], openScratchFolders: [], scratchCollapsed: false })
    mocks.setTreeNode.mockResolvedValue({ collapsedModules: ["m1"], openFolders: [], openScratchFolders: [], scratchCollapsed: false })
    mocks.scratchpad.mockResolvedValue([])
    mocks.scratchFolders.mockResolvedValue([])
    mocks.config.mockResolvedValue({ queryInPath: "keep" })
    mocks.moduleDetail.mockImplementation(async (id: string) => detail(id, id === "m1" ? "Orders" : "Child"))
    mocks.presetsAll.mockResolvedValue([])
  })

  it("sends one PUT for a module chevron click", async () => {
    render(<Apiker />)
    const row = await screen.findByTitle("Orders")
    expect(row.getAttribute("aria-expanded")).toBe("true")

    fireEvent.click(row)

    expect(mocks.setTreeNode).toHaveBeenCalledTimes(1)
    expect(mocks.setTreeNode).toHaveBeenCalledWith({ section: "collapsedModules", key: "m1", open: false })
    await waitFor(() => expect(screen.getByTitle("Orders").getAttribute("aria-expanded")).toBe("false"))
  })

  it("applies an apiker-tree signal without re-reading the tree", async () => {
    render(<Apiker />)
    await screen.findByTitle("Orders")
    const treeCalls = mocks.tree.mock.calls.length
    mocks.treeState.mockResolvedValueOnce({ collapsedModules: ["m1"], openFolders: [], openScratchFolders: [], scratchCollapsed: false })

    await act(async () => {
      mocks.listener.current?.onApikerTree?.()
    })

    await waitFor(() => expect(screen.getByTitle("Orders").getAttribute("aria-expanded")).toBe("false"))
    expect(mocks.tree).toHaveBeenCalledTimes(treeCalls)
    expect(mocks.setTreeNode).not.toHaveBeenCalled()
  })
})
