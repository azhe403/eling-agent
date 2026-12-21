import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"
import { render, screen, fireEvent, waitFor } from "@testing-library/react"

import { SkillCard } from "./SkillCard"
import { renameSeedFor, SkillDetailPanel } from "./SkillDetailPanel"
import { SkillsList } from "./SkillsList"

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ children, label }: { children?: React.ReactNode; label: string }) => (
    <header>
      <span>{label}</span>
      {children}
    </header>
  ),
}))

// SkillsList reads filter state through next/navigation (URL-backed
// persistence); stub the router surface deterministically.
vi.mock("next/navigation", () => ({
  useSearchParams: () => new URLSearchParams(),
  usePathname: () => "/dashboard/skills",
  useRouter: () => ({
    replace: vi.fn(),
    push: vi.fn(),
  }),
}))

/**
 * Wire fixtures use neutral names only — no real skill names — and an
 * in-memory catalog the stub can trash, restore and filter so the trash flow
 * is exercised end to end.
 */

const env = (data: unknown, init?: ResponseInit) =>
  new Response(JSON.stringify({ code: "ok", message: "ok", data }), {
    status: 200,
    headers: { "Content-Type": "application/json" },
    ...init,
  })

const errEnv = (status: number, code: string, message: string) =>
  new Response(JSON.stringify({ code, message, data: null }), {
    status,
    headers: { "Content-Type": "application/json" },
  })

const ELING_ID = "01jfixtureelingskill000000001"
const EXTERNAL_ID = "01jfixtureexternalskill0000001"

const elingSummary = {
  id: ELING_ID,
  name: "fixture-eling-skill",
  description: "Fixture skill owned by Eling",
  path: "/catalog/skills/fixture-eling-skill/SKILL.md",
  origin: "eling",
  tags: ["alpha"],
  updatedAt: "2026-11-10T08:00:00Z",
}

const externalSummary = {
  id: EXTERNAL_ID,
  name: "fixture-external-skill",
  description: "Fixture skill owned by other tooling",
  path: "/catalog/skills/fixture-external-skill/SKILL.md",
  origin: "external",
  tags: ["beta"],
  updatedAt: "2026-11-09T08:00:00Z",
}

const SOURCED_ID = "01jfixturesourcedskill0000001"

const sourcedSummary = {
  id: SOURCED_ID,
  name: "fixture-sourced-skill",
  description: "Fixture skill sourced from another tool",
  path: "/source/skills/fixture-sourced-skill/SKILL.md",
  origin: "external",
  source: { upstream: "opencode", tracked: true },
  tags: ["gamma"],
  updatedAt: "2026-11-08T08:00:00Z",
}

const elingDetail = {
  ...elingSummary,
  body: "# fixture-eling-skill\n\nFixture body for the Eling-managed skill.",
  relatedMemories: [{ id: "01jfixturememory0000000001", scope: "global", relation: "implements" }],
  relatedSnippets: [],
  createdAt: "2026-10-01T08:00:00Z",
}

const externalDetail = {
  ...externalSummary,
  body: "# fixture-external-skill\n\nFixture body for the externally managed skill.",
  relatedMemories: [],
  relatedSnippets: [{ id: "01jfixturesnippet000000001", relation: "references" }],
  createdAt: "2026-10-02T08:00:00Z",
}

const sourcedDetail = {
  ...sourcedSummary,
  body: "# fixture-sourced-skill\n\nFixture body for the sourced skill.",
  relatedMemories: [],
  relatedSnippets: [],
  createdAt: "2026-10-03T08:00:00Z",
}

const state = {
  listUrls: [] as string[],
  storeWrites: [] as Array<{ method: string; body: Record<string, unknown> | null }>,
  storeRepositories: [] as Array<{ key: string; url: string; enabled: boolean; autoSync?: boolean }>,
  repoAddTimesOut: false,
  installed: [] as Array<{
    name: string
    repoKey: string
    installedCommit: string
    currentCommit: string | null
    updateAvailable: boolean
  }>,
  trashed: new Set<string>(),
  adopted: new Set<string>(),
  putBodies: [] as Array<Record<string, unknown>>,
  deleteCalls: [] as string[],
  restoreCalls: [] as string[],
  adoptCalls: [] as string[],
  copyUrls: [] as string[],
  renameBodies: [] as Array<Record<string, unknown>>,
  rescanReport: {
    discovered: 0,
    external: 0,
    missing: 0,
    renamed: 0,
    failed: 0,
    failures: [] as Array<{ path: string; reason: string }>,
    failuresTruncated: false,
  },
}

function summaryFor<T extends { id: string; origin: string }>(base: T) {
  return state.adopted.has(base.id) ? { ...base, origin: "eling" } : base
}

function detailFor<T extends { id: string; origin: string }>(base: T) {
  return state.adopted.has(base.id) ? { ...base, origin: "eling" } : base
}

function listEnvelope(originParam: string | null, includeTrashed: boolean) {
  let items = [summaryFor(elingSummary), summaryFor(externalSummary), summaryFor(sourcedSummary)]
  if (originParam) items = items.filter((s) => s.origin === originParam)
  if (!includeTrashed) items = items.filter((s) => !state.trashed.has(s.id))
  return {
    items,
    metadata: { total: 3, matching: items.length, limit: 100, offset: 0 },
  }
}

beforeEach(() => {
  // The page restores its last position from localStorage (URL param >
  // saved position > default). Tests must not leak a previously selected
  // skill into the next mount.
  localStorage.clear()
  state.listUrls = []
  state.storeWrites = []
  state.storeRepositories = []
  state.repoAddTimesOut = false
  state.installed = []
  state.trashed = new Set()
  state.adopted = new Set()
  state.putBodies = []
  state.deleteCalls = []
  state.restoreCalls = []
  state.adoptCalls = []
  state.copyUrls = []
  state.renameBodies = []
  state.rescanReport = {
    discovered: 0,
    external: 0,
    missing: 0,
    renamed: 0,
    failed: 0,
    failures: [],
    failuresTruncated: false,
  }

  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = (init?.method ?? "GET").toUpperCase()

      if (url.includes("/api/skills/rescan") && method === "POST") {
        return env(state.rescanReport)
      }

      const restoreMatch = url.match(/\/api\/skills\/([^/?]+)\/restore/)
      if (restoreMatch && method === "POST") {
        const id = decodeURIComponent(restoreMatch[1])
        state.restoreCalls.push(id)
        state.trashed.delete(id)
        return env(id === ELING_ID ? elingDetail : detailFor(externalDetail))
      }

      const adoptMatch = url.match(/\/api\/skills\/([^/?]+)\/adopt/)
      if (adoptMatch && method === "POST") {
        const id = decodeURIComponent(adoptMatch[1])
        state.adoptCalls.push(id)
        state.adopted.add(id)
        return env(id === ELING_ID ? elingDetail : detailFor(externalDetail))
      }

      const copyMatch = url.match(/\/api\/skills\/([^/?]+)\/copy(\?.*)?$/)
      if (copyMatch && method === "POST") {
        state.copyUrls.push(url)
        return env(detailFor(externalDetail))
      }

      const renameMatch = url.match(/\/api\/skills\/([^/?]+)\/rename$/)
      if (renameMatch && method === "POST") {
        const id = decodeURIComponent(renameMatch[1])
        const body = JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>
        state.renameBodies.push({ id, ...body })
        return env({ ...externalDetail, name: String(body.name ?? externalDetail.name) })
      }

      const idMatch = url.match(/\/api\/skills\/([^/?]+)(?:\?.*)?$/)
      if (idMatch && method === "GET") {
        const id = decodeURIComponent(idMatch[1])
        if (state.trashed.has(id)) {
          return errEnv(404, "skill_not_found", "No skill with that id exists.")
        }
        if (id === ELING_ID) return env(elingDetail)
        if (id === EXTERNAL_ID) return env(detailFor(externalDetail))
        if (id === SOURCED_ID) return env(detailFor(sourcedDetail))
        return errEnv(404, "skill_not_found", "No skill with that id exists.")
      }
      if (idMatch && method === "PUT") {
        const id = decodeURIComponent(idMatch[1])
        const body = JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>
        state.putBodies.push({ id, ...body })
        return env({ ...elingDetail, ...body, name: body.name ?? elingDetail.name })
      }
      if (idMatch && method === "DELETE") {
        const id = decodeURIComponent(idMatch[1])
        state.deleteCalls.push(id)
        state.trashed.add(id)
        return env({ trashed: true })
      }

      if (url.includes("/api/skills/store/installed")) {
        if (method === "POST" || method === "DELETE") {
          state.storeWrites.push({ method, body: null })
          return method === "DELETE" ? new Response(null, { status: 204 }) : env({})
        }
        return env(state.installed)
      }

      if (url.includes("/api/skills/store/repositories")) {
        if (method === "POST") {
          const body = JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>
          state.storeWrites.push({ method, body })
          if (state.repoAddTimesOut) {
            // The proxy gives up while the server still saves the repository.
            state.storeRepositories.push({ key: String(body.key), url: String(body.url), enabled: true })
            return new Response("Internal Server Error", { status: 500 })
          }
          return env({ key: "official", url: "https://example.com/skills.git", enabled: true })
        }
        if (method === "PUT") {
          state.storeWrites.push({
            method,
            body: JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>,
          })
          return env({})
        }
        if (method === "DELETE") {
          state.storeWrites.push({ method, body: null })
          return new Response(null, { status: 204 })
        }
        return env(state.storeRepositories)
      }
      if (url.includes("/api/skills/store/refresh") && method === "POST") {
        state.storeWrites.push({ method, body: { refresh: true } })
        return env({ refreshed: 0, failed: 0, errors: [] })
      }

      if (method === "GET" && url.includes("/api/skills")) {
        state.listUrls.push(url)
        const parsed = new URL(url, "http://localhost")
        const originParam = parsed.searchParams.get("origin")
        const includeTrashed = parsed.searchParams.get("includeTrashed") === "true"
        if (parsed.searchParams.get("tag") === "gamma") {
          return env({ items: [], metadata: { total: 3, matching: 0, limit: 100, offset: 0 } })
        }
        return env(listEnvelope(originParam, includeTrashed))
      }

      return errEnv(404, "not_found", `unstubbed request: ${method} ${url}`)
    }),
  )

  Object.defineProperty(window, "matchMedia", {
    writable: true,
    configurable: true,
    value: vi.fn((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addEventListener: () => {},
      removeEventListener: () => {},
      addListener: () => {},
      removeListener: () => {},
      dispatchEvent: () => false,
    })),
  })
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe("SkillsList", () => {
  it("rescan reporting failures shows an expandable list of path — reason", async () => {
    state.rescanReport = {
      discovered: 0,
      external: 1,
      missing: 0,
      renamed: 0,
      failed: 1,
      failures: [
        { path: "/catalog/skills/broken-fixture", reason: "frontmatter YAML invalid" },
      ],
      failuresTruncated: false,
    }

    render(<SkillsList />)
    fireEvent.click(screen.getByRole("button", { name: /rescan catalog/i }))

    // The rescan banner keeps its stable text and reports the failure count.
    expect(await screen.findByText(/Rescan complete — .* failed 1\./)).toBeTruthy()

    // The expandable list under the banner shows mono path + dim reason.
    expect(await screen.findByText("1 folder failed to index")).toBeTruthy()
    expect(screen.getByText("/catalog/skills/broken-fixture")).toBeTruthy()
    expect(screen.getByText(/frontmatter YAML invalid/)).toBeTruthy()

    // Collapsing hides the rows again.
    fireEvent.click(screen.getByRole("button", { name: /collapse failed folders/i }))
    expect(screen.queryByText(/frontmatter YAML invalid/)).toBeNull()
  })

  it("renders skill cards from the envelope and filters by origin", async () => {
    render(<SkillsList />)
    expect(await screen.findByText("fixture-eling-skill")).toBeTruthy()
    expect(screen.getByText("fixture-external-skill")).toBeTruthy()

    fireEvent.click(screen.getByRole("button", { name: "External" }))
    await waitFor(() => expect(screen.queryByText("fixture-eling-skill")).toBeNull())
    expect(screen.getByText("fixture-external-skill")).toBeTruthy()
  })

  it("offers to clear filters when the list is empty", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByRole("button", { name: "#gamma" }))

    expect(await screen.findByText("No skills match this filter.")).toBeTruthy()
    fireEvent.click(screen.getByRole("button", { name: /clear filters/i }))

    expect(await screen.findByText("fixture-eling-skill")).toBeTruthy()
  })

  it("opens the detail panel on card click; external skills allow delete and edit", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))

    // Detail fetch lands → read-only hint appears; edit and delete are enabled.
    expect(await screen.findByText(/managed by other tooling/i)).toBeTruthy()
    expect(screen.getByRole("button", { name: /^edit$/i })).toHaveProperty("disabled", false)
    expect(screen.getByRole("button", { name: /delete skill/i })).toHaveProperty("disabled", false)
  })

  it("store-installed skills offer edit but not adopt", async () => {
    render(
      <SkillDetailPanel
        summary={{ ...externalSummary, tags: ["skill-store"] }}
        detail={{ ...externalDetail, tags: ["skill-store"] }}
        detailLoading={false}
        detailError={null}
        createMode={false}
        trashMode={false}
        onClose={() => {}}
        onSaveEdit={async () => {}}
        onCreate={async () => {}}
        onDelete={() => {}}
        onRestore={() => {}}
        onAdopt={() => {}}
        onCopy={() => {}}
        onRename={async () => {}}
      />,
    )

    expect(screen.getByRole("button", { name: /^edit$/i })).toHaveProperty("disabled", false)
    expect(screen.queryByRole("button", { name: "Adopt skill" })).toBeNull()
  })

  it("external skill shows Adopt; confirming adopts in place", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))

    expect(await screen.findByText(/managed by other tooling/i)).toBeTruthy()
    expect(screen.getByRole("button", { name: "Adopt skill" })).toBeTruthy()
    // Edit is already open to external skills - it warns before entering.
    expect(screen.getByRole("button", { name: /^edit$/i })).toHaveProperty("disabled", false)

    fireEvent.click(screen.getByRole("button", { name: "Adopt skill" }))

    // The confirm dialog names the skill; its path appears (panel header + dialog).
    expect(await screen.findByText(/Ownership moves to Eling in place/i)).toBeTruthy()
    expect(
      (await screen.findAllByText("/catalog/skills/fixture-external-skill/SKILL.md")).length,
    ).toBeGreaterThanOrEqual(2)

    fireEvent.click(screen.getByRole("button", { name: /^adopt$/i }))

    await waitFor(() => expect(state.adoptCalls).toEqual([EXTERNAL_ID]))
    // The panel refreshed in place: Eling-managed view, Adopt gone.
    await waitFor(() =>
      expect(screen.getByRole("button", { name: /^edit$/i })).toHaveProperty("disabled", false),
    )
    expect(screen.queryByRole("button", { name: "Adopt skill" })).toBeNull()
  })

  it("warns before editing an external skill and then saves in place", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))
    await screen.findAllByText(/fixture body for the externally managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: /^edit$/i }))

    // The first click only warns: the file belongs to another tool.
    expect((await screen.findAllByText(/owned by other tooling/i)).length).toBeGreaterThan(0)
    fireEvent.click(screen.getByRole("button", { name: /edit anyway/i }))

    // The form opens with the name locked - external skills cannot be renamed.
    expect((screen.getByLabelText(/^name$/i) as HTMLInputElement).disabled).toBe(true)
    fireEvent.change(screen.getByLabelText(/^description$/i), {
      target: { value: "edited external" },
    })
    fireEvent.click(screen.getByRole("button", { name: /^save$/i }))

    await waitFor(() => expect(state.putBodies).toHaveLength(1))
    expect(state.putBodies[0]).toMatchObject({ id: EXTERNAL_ID, description: "edited external" })
  })

  it("delete external skill confirms with the external dialog and moves it to trash", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))
    await screen.findAllByText(/fixture body for the externally managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: /delete skill/i }))

    // The confirm dialog names the skill and the external trash path.
    expect(await screen.findByText("Delete External Skill?")).toBeTruthy()
    expect(screen.getByText(/managed by external tooling/i)).toBeTruthy()
    expect(screen.getByText(/\.trash\/skills\/fixture-external-skill\//)).toBeTruthy()

    fireEvent.click(screen.getByRole("button", { name: /move to trash/i }))

    await waitFor(() => expect(state.deleteCalls).toEqual([EXTERNAL_ID]))
    await waitFor(() => expect(screen.queryByText("fixture-external-skill")).toBeNull())
  })

  it("restores a trashed external skill from trash view", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))
    await screen.findAllByText(/fixture body for the externally managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: /delete skill/i }))
    fireEvent.click(await screen.findByRole("button", { name: /move to trash/i }))
    await waitFor(() => expect(state.deleteCalls).toEqual([EXTERNAL_ID]))

    // Trash view re-includes the trashed external row; Restore is offered.
    fireEvent.click(screen.getByRole("switch", { name: /show trashed/i }))
    expect(await screen.findByText("fixture-external-skill")).toBeTruthy()

    fireEvent.click(screen.getByText("fixture-external-skill"))
    fireEvent.click(await screen.findByRole("button", { name: /restore/i }))

    await waitFor(() => expect(state.restoreCalls).toEqual([EXTERNAL_ID]))
  })

  it("save calls PUT /api/skills/{id} and returns to view mode", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-eling-skill"))
    // Detail must land before Edit is enabled (canEdit requires the full skill).
    await screen.findAllByText(/fixture body for the Eling-managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: /^edit$/i }))
    const description = screen.getByLabelText(/^description$/i)
    fireEvent.change(description, { target: { value: "updated fixture description" } })
    fireEvent.click(screen.getByRole("button", { name: /^save$/i }))

    await waitFor(() => expect(state.putBodies).toHaveLength(1))
    expect(state.putBodies[0]).toMatchObject({
      id: ELING_ID,
      name: "fixture-eling-skill",
      description: "updated fixture description",
    })

    // View mode is back: the edit affordance returns and the form is gone.
    expect(await screen.findByRole("button", { name: /^edit$/i })).toBeTruthy()
    expect(screen.queryByLabelText(/^description$/i)).toBeNull()
  })

  it("delete moves an eling skill to trash, and trash view offers restore", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-eling-skill"))
    await screen.findAllByText(/fixture body for the Eling-managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: /delete skill/i }))
    fireEvent.click(await screen.findByRole("button", { name: /move to trash/i }))

    await waitFor(() => expect(state.deleteCalls).toEqual([ELING_ID]))
    await waitFor(() => expect(screen.queryByText("fixture-eling-skill")).toBeNull())

    // Trash view re-includes the trashed row and swaps Restore in for Edit/Delete.
    fireEvent.click(screen.getByRole("switch", { name: /show trashed/i }))
    expect(await screen.findByText("fixture-eling-skill")).toBeTruthy()

    fireEvent.click(screen.getByText("fixture-eling-skill"))
    fireEvent.click(await screen.findByRole("button", { name: /restore/i }))

    await waitFor(() => expect(state.restoreCalls).toEqual([ELING_ID]))
  })

  it("renders the skill store section", async () => {
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    expect(await screen.findByText("Skill store")).toBeTruthy()
    expect(await screen.findByText(/no repositories configured/i)).toBeTruthy()
  })

  it("the Store view asks for store-sourced skills only", async () => {
    render(<SkillsList />)
    expect(await screen.findByRole("button", { name: "#alpha" })).toBeTruthy()

    fireEvent.click(screen.getByRole("tab", { name: "Store" }))

    await waitFor(() => expect(state.listUrls.some((u) => u.includes("source=store"))).toBe(true))
    // Store has its own sub-tabs; the tag strip belongs to the list views.
    expect(screen.queryByRole("button", { name: "#alpha" })).toBeNull()
  })

  it("filters the Store view by installation status", async () => {
    const card = (name: string) => screen.queryByRole("button", { name: `View skill ${name}` })
    state.installed = [
      {
        name: "fixture-external-skill",
        repoKey: "official",
        installedCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        currentCommit: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        updateAvailable: false,
      },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Store" }))

    // All: every snapshot row.
    expect(await screen.findByRole("button", { name: "View skill fixture-eling-skill" })).toBeTruthy()
    expect(card("fixture-external-skill")).toBeTruthy()

    fireEvent.click(screen.getByRole("tab", { name: "Installed" }))
    await waitFor(() => expect(card("fixture-eling-skill")).toBeNull())
    expect(card("fixture-external-skill")).toBeTruthy()

    fireEvent.click(screen.getByRole("tab", { name: "Not installed" }))
    await waitFor(() => expect(card("fixture-external-skill")).toBeNull())
    expect(card("fixture-eling-skill")).toBeTruthy()
  })

  it("adds a store repository from the panel", async () => {
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))
    await screen.findByText(/no repositories configured/i)

    fireEvent.change(screen.getByLabelText("Repository URL"), {
      target: { value: "https://example.com/skills.git" },
    })
    fireEvent.click(screen.getByRole("button", { name: /add repository/i }))

    await waitFor(() =>
      expect(state.storeWrites).toEqual([
        {
          method: "POST",
          body: { key: "example-com-skills", url: "https://example.com/skills.git" },
        },
      ]),
    )
  })

  it("updates and uninstalls an installed store skill", async () => {
    state.installed = [
      {
        name: "demo-skill",
        repoKey: "official",
        installedCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        currentCommit: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        updateAvailable: true,
      },
    ]

    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Updates" }))

    fireEvent.click(await screen.findByRole("button", { name: /update demo-skill/i }))
    await waitFor(() => expect(state.storeWrites).toContainEqual({ method: "POST", body: null }))

    fireEvent.click(screen.getByRole("button", { name: /uninstall demo-skill/i }))
    await waitFor(() => expect(state.storeWrites).toContainEqual({ method: "DELETE", body: null }))
  })

  it("summarizes the installed store list as up to date or with pending updates", async () => {
    state.installed = [
      {
        name: "demo-skill",
        repoKey: "official",
        installedCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        currentCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        updateAvailable: false,
      },
    ]

    const { unmount } = render(<SkillsList />)
    expect(await screen.findByText("all up to date")).toBeTruthy()
    // Up-to-date copies are not listed in the Updates view.
    expect(screen.queryByRole("button", { name: /uninstall demo-skill/i })).toBeNull()
    unmount()

    state.installed = [
      {
        name: "demo-skill",
        repoKey: "official",
        installedCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        currentCommit: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        updateAvailable: true,
      },
    ]
    render(<SkillsList />)
    expect(await screen.findByText("1 update available")).toBeTruthy()
  })

  it("checks for updates by fetching the repositories and reloading the installed list", async () => {
    state.installed = []
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Updates" }))

    state.installed = [
      {
        name: "demo-skill",
        repoKey: "official",
        installedCommit: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        currentCommit: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        updateAvailable: true,
      },
    ]
    fireEvent.click(await screen.findByRole("button", { name: /check for updates/i }))

    await waitFor(() => expect(state.storeWrites).toContainEqual({ method: "POST", body: { refresh: true } }))
    expect(await screen.findByText("1 update available")).toBeTruthy()
  })

  it("toggles auto sync on a store repository", async () => {
    state.storeRepositories = [
      { key: "official", url: "https://example.com/skills.git", enabled: true, autoSync: false },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    fireEvent.click(await screen.findByRole("button", { name: /toggle auto sync for official/i }))

    await waitFor(() =>
      expect(state.storeWrites).toContainEqual({
        method: "PUT",
        body: {
          key: "official",
          url: "https://example.com/skills.git",
          enabled: true,
          autoSync: true,
        },
      }),
    )
  })

  it("derives the repository key from the URL", async () => {
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    // No key field at all: the user only pastes the URL.
    expect(await screen.findByLabelText("Repository URL")).toBeTruthy()
    expect(screen.queryByLabelText("Repository key")).toBeNull()
    expect(screen.queryByText(/the repository key is generated from this url/i)).toBeNull()

    fireEvent.change(screen.getByLabelText("Repository URL"), {
      target: { value: "https://github.com/miqdadbadjuber/anti-slop.git" },
    })
    fireEvent.click(screen.getByRole("button", { name: /add repository/i }))

    await waitFor(() =>
      expect(state.storeWrites).toContainEqual({
        method: "POST",
        body: {
          key: "github-com-miqdadbadjuber-anti-slop",
          url: "https://github.com/miqdadbadjuber/anti-slop.git",
        },
      }),
    )
  })

  it("enables or disables a store repository from the switch", async () => {
    state.storeRepositories = [
      { key: "official", url: "https://example.com/skills.git", enabled: true },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    expect(
      (await screen.findByRole("link", { name: /open official in a new tab/i })).getAttribute("href"),
    ).toBe("https://example.com/skills.git")

    fireEvent.click(screen.getByRole("switch", { name: /enable official/i }))

    await waitFor(() =>
      expect(state.storeWrites).toContainEqual({
        method: "PUT",
        body: { key: "official", url: "https://example.com/skills.git", enabled: false },
      }),
    )
  })

  it("edits a store repository URL", async () => {
    state.storeRepositories = [
      { key: "official", url: "https://example.com/old.git", enabled: true },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    fireEvent.click(await screen.findByRole("button", { name: /edit official/i }))
    fireEvent.change(screen.getByLabelText(/repository url for official/i), {
      target: { value: "https://example.com/new.git" },
    })
    fireEvent.click(screen.getByRole("button", { name: /^save$/i }))

    await waitFor(() =>
      expect(state.storeWrites).toContainEqual({
        method: "PUT",
        body: { key: "official", url: "https://example.com/new.git", enabled: true },
      }),
    )
  })

  it("refuses a repository that is already added without sending a request", async () => {
    state.storeRepositories = [
      { key: "official", url: "https://example.com/skills.git", enabled: true },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    await screen.findByRole("link", { name: /open official in a new tab/i })
    fireEvent.change(screen.getByLabelText("Repository URL"), {
      target: { value: "https://example.com/skills" },
    })
    fireEvent.click(screen.getByRole("button", { name: /add repository/i }))

    expect(await screen.findByText(/already added as 'official'/i)).toBeTruthy()
    expect(state.storeWrites).toEqual([])
  })

  it("treats an add whose request timed out as added when the server saved it", async () => {
    state.repoAddTimesOut = true
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    fireEvent.change(await screen.findByLabelText("Repository URL"), {
      target: { value: "https://github.com/shadcn-ui/ui" },
    })
    fireEvent.click(screen.getByRole("button", { name: /add repository/i }))

    expect(await screen.findByText(/the clone took longer than the request/i)).toBeTruthy()
    expect(screen.queryByText("Internal Server Error")).toBeNull()
    expect(await screen.findByRole("link", { name: /open github-com-shadcn-ui-ui in a new tab/i })).toBeTruthy()
  })

  it("turns a repository URL into an edit field when it is clicked", async () => {
    state.storeRepositories = [
      { key: "official", url: "https://example.com/old.git", enabled: true },
    ]
    render(<SkillsList />)
    fireEvent.click(screen.getByRole("tab", { name: "Repositories" }))

    const url = await screen.findByRole("button", { name: /edit the url of official/i })
    expect(url.getAttribute("title")).toMatch(/click to edit/i)
    fireEvent.click(url)

    expect(
      (screen.getByLabelText(/repository url for official/i) as HTMLInputElement).value,
    ).toBe("https://example.com/old.git")
  })

  it("offers install on a store-sourced card", () => {
    const onInstall = vi.fn()
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:official", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        onInstall={onInstall}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: /install fixture-external-skill/i }))
    expect(onInstall).toHaveBeenCalledTimes(1)
  })

  it("offers copy on a sourced external card but not on a store card", () => {
    const onCopy = vi.fn()
    const { unmount } = render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "opencode", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        onCopy={onCopy}
      />,
    )

    fireEvent.click(screen.getByRole("button", { name: /copy fixture-external-skill/i }))
    expect(onCopy).toHaveBeenCalledTimes(1)
    unmount()

    // Store rows install through the store, they are never copied.
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:official", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        onCopy={onCopy}
      />,
    )
    expect(screen.queryByRole("button", { name: /copy fixture-external-skill/i })).toBeNull()
  })

  it("copies or moves a sourced skill from the confirm dialog", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByRole("button", { name: /copy fixture-sourced-skill/i }))

    expect(await screen.findByText(/copy or move fixture-sourced-skill/i)).toBeTruthy()
    fireEvent.click(screen.getByRole("button", { name: /^move$/i }))

    await waitFor(() =>
      expect(state.copyUrls).toEqual([expect.stringContaining("/copy?move=true")]),
    )
  })

  it("seeds the rename dialog from the base name", () => {
    expect(renameSeedFor("target-authoring-opencode", "opencode", true)).toBe("target-authoring")
    expect(renameSeedFor("target-authoring-opencode-2", "opencode", true)).toBe("target-authoring")
    expect(renameSeedFor("not-namespaced", "opencode", true)).toBe("not-namespaced")
    expect(renameSeedFor("plain-skill", undefined, false)).toBe("plain-skill")
  })

  it("renames a skill from the rename dialog", async () => {
    render(<SkillsList />)
    fireEvent.click(await screen.findByText("fixture-external-skill"))
    await screen.findAllByText(/fixture body for the externally managed skill/i)

    fireEvent.click(await screen.findByRole("button", { name: "Rename skill" }))
    fireEvent.change(await screen.findByLabelText("New skill name"), {
      target: { value: "renamed-external" },
    })
    fireEvent.click(screen.getByRole("button", { name: /^rename$/i }))

    await waitFor(() =>
      expect(state.renameBodies).toEqual([{ id: EXTERNAL_ID, name: "renamed-external" }]),
    )
  })

  it("shows the source badge for a sourced external skill", () => {
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "opencode", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
      />,
    )

    expect(screen.getByText("opencode")).toBeTruthy()
  })

  it("hides provenance badges when the view makes them redundant", () => {
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:official", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        showProvenance={false}
        showTags={false}
      />,
    )

    expect(screen.queryByText("external")).toBeNull()
    expect(screen.queryByText("store:official")).toBeNull()
    expect(screen.queryByText("#beta")).toBeNull()
  })

  it("names the store repository a store row comes from", () => {
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:github-com-org-skills", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        showProvenance={false}
        showRepository
      />,
    )

    expect(screen.getByText("github-com-org-skills")).toBeTruthy()
  })

  it("names the repository of an installed copy from its store tag", () => {
    render(
      <SkillCard
        skill={{ ...externalSummary, source: undefined, tags: ["skill-store", "store-github-com-org-skills"] }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        showProvenance={false}
        showRepository
      />,
    )

    expect(screen.getByText("github-com-org-skills")).toBeTruthy()
  })

  it("offers delete on an installed copy but not on a store snapshot row", () => {
    const { rerender } = render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:official", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        onDelete={() => {}}
      />,
    )
    expect(screen.queryByRole("button", { name: `Delete ${externalSummary.name}` })).toBeNull()

    rerender(
      <SkillCard
        skill={{ ...externalSummary, source: undefined }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        onDelete={() => {}}
      />,
    )
    expect(screen.getByRole("button", { name: `Delete ${externalSummary.name}` })).toBeTruthy()
  })

  it("shows no repository badge unless the view asks for it", () => {
    render(
      <SkillCard
        skill={{ ...externalSummary, source: { upstream: "store:github-com-org-skills", tracked: true } }}
        selected={false}
        trashMode={false}
        onSelect={() => {}}
        showProvenance={false}
      />,
    )

    expect(screen.queryByText("github-com-org-skills")).toBeNull()
  })
})
