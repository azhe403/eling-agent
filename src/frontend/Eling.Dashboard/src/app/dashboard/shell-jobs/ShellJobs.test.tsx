import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { ShellJobs } from "./ShellJobs"

const apiFetch = vi.hoisted(() => vi.fn())

vi.mock("@/lib/api", () => ({
  apiFetch,
  ApiError: class ApiError extends Error {},
}))

const nav = vi.hoisted(() => ({ search: "", replace: vi.fn() }))

// The workspace breakpoint is the only media query on this page.
const media = vi.hoisted(() => ({ wide: false }))

vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: nav.replace, push: vi.fn() }),
  usePathname: () => "/dashboard/shell-jobs",
  useSearchParams: () => new URLSearchParams(nav.search),
}))

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ label }: { label: string }) => <div>{label}</div>,
}))

vi.mock("@/components/workspaces/use-workspace-rows", () => ({
  useWorkspaceRows: () => ({
    rows: [{ root: "/workspace/bbone", alive: true, repositoryRoot: null }],
    error: null,
    reload: vi.fn(),
  }),
}))

vi.mock("@/components/workspaces/workspace-scope-panel", () => ({
  WorkspaceScopePanel: ({
    onSelectOnly,
    onSelectAll,
  }: {
    onSelectOnly: (root: string) => void
    onSelectAll: () => void
  }) => (
    <nav aria-label="Workspace scope">
      <button onClick={() => onSelectOnly("/workspace/bbone")}>Only svc</button>
      <button onClick={onSelectAll}>All workspaces</button>
    </nav>
  ),
}))

vi.mock("@/components/workspaces/workspace-select", () => ({
  WorkspaceSelect: ({
    onSelectOnly,
    onSelectAll,
  }: {
    onSelectOnly: (root: string) => void
    onSelectAll: () => void
  }) => (
    <div>
      Workspace select
      <button onClick={() => onSelectOnly("/workspace/bbone")}>Pick svc</button>
      <button onClick={onSelectAll}>Pick all</button>
    </div>
  ),
}))

const job = (id: string, command: string, workingDirectory: string) => ({
  id,
  command,
  workingDirectory,
  pid: 1,
  processStartTicks: 1,
  status: "Stopped",
  startedAt: "2026-12-05T00:00:00Z",
  finishedAt: null,
  exitCode: null,
  logPath: "",
  exitCodePath: "",
  stopReason: null,
})

describe("ShellJobs page", () => {
  beforeEach(() => {
    media.wide = false
    vi.stubGlobal("matchMedia", (query: string) => ({
      matches: media.wide && query.includes("1536"),
      media: query,
      onchange: null,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      addListener: vi.fn(),
      removeListener: vi.fn(),
      dispatchEvent: vi.fn(),
    }))
    nav.search = ""
    nav.replace.mockReset()
    nav.replace.mockImplementation((url: string) => {
      nav.search = url.split("?")[1] ?? ""
    })
    window.localStorage.clear()
    apiFetch.mockReset()
    apiFetch.mockImplementation((url: string) =>
      String(url).startsWith("/api/shell/jobs")
        ? Promise.resolve([
            job("a", "pnpm dev", "/workspace/eling-agent"),
            job("b", "wails dev", "/workspace/bbone"),
          ])
        : Promise.resolve({}),
    )
  })

  it("shows the static workspace panel beside the list above the workspace breakpoint", async () => {
    media.wide = true
    render(<ShellJobs />)

    expect(screen.getByRole("navigation", { name: "Workspace scope" })).toBeDefined()
    expect(await screen.findByText("pnpm dev")).toBeDefined()
    expect(screen.getByText("wails dev")).toBeDefined()
  })

  it("replaces the panel with the floating picker below the breakpoint", async () => {
    media.wide = false
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")

    expect(screen.queryByRole("navigation", { name: "Workspace scope" })).toBeNull()
    expect(screen.getByText("Workspace select")).toBeDefined()
  })

  it("narrows the list from the picker and writes the scope to the address and storage", async () => {
    media.wide = false
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")

    fireEvent.click(screen.getByRole("button", { name: "Pick svc" }))

    await waitFor(() => expect(screen.queryByText("pnpm dev")).toBeNull())
    expect(screen.getByText("wails dev")).toBeDefined()
    expect(nav.replace.mock.calls.at(-1)?.[0]).toContain("workspace=")
    expect(window.localStorage.getItem("eling:shell-jobs:workspace")).toBe("/workspace/bbone")
  })

  it("narrows the list to the picked workspace and writes it to the address and storage", async () => {
    media.wide = true
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")

    fireEvent.click(screen.getByRole("button", { name: "Only svc" }))

    await waitFor(() => expect(screen.queryByText("pnpm dev")).toBeNull())
    expect(screen.getByText("wails dev")).toBeDefined()
    expect(nav.replace.mock.calls.at(-1)?.[0]).toContain("workspace=")
    expect(window.localStorage.getItem("eling:shell-jobs:workspace")).toBe("/workspace/bbone")
  })

  it("clears the address and storage again on All workspaces", async () => {
    media.wide = true
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")

    fireEvent.click(screen.getByRole("button", { name: "Only svc" }))
    fireEvent.click(screen.getByRole("button", { name: "All workspaces" }))

    await waitFor(() => expect(screen.getByText("pnpm dev")).toBeDefined())
    expect(window.localStorage.getItem("eling:shell-jobs:workspace")).toBeNull()
    expect(nav.replace.mock.calls.at(-1)?.[0]).not.toContain("workspace=")
  })

  it("resumes the saved workspace on a bare address, and the address wins when it carries one", async () => {
    window.localStorage.setItem("eling:shell-jobs:workspace", "/workspace/bbone")
    const resumed = render(<ShellJobs />)
    await screen.findByText("wails dev")
    expect(screen.queryByText("pnpm dev")).toBeNull()
    resumed.unmount()

    nav.search = "workspace=%2Fworkspace%2Feling-agent"
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")
    expect(screen.queryByText("wails dev")).toBeNull()
  })

  it("keeps the sort in the request and leaves the workspace out of it", async () => {
    nav.search = "sort=status&order=desc"
    render(<ShellJobs />)
    await screen.findByText("pnpm dev")

    const urls = apiFetch.mock.calls.map(([url]) => String(url)).filter((url) => url.startsWith("/api/shell/jobs"))
    expect(urls).toContain("/api/shell/jobs?sort=status&order=desc")
    expect(urls.some((url) => url.includes("workspace"))).toBe(false)
  })
})
