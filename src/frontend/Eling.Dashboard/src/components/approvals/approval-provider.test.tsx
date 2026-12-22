import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { ApprovalProvider, useApprovalDialog } from "./approval-provider"
import type { ApprovalAllowance, ApprovalItem, ApprovalSource } from "./approval-source"

let pathname = "/dashboard/databases"
vi.mock("next/navigation", () => ({ usePathname: () => pathname }))

let signal: () => void = () => {}
vi.mock("@/hooks/use-db-approval-stream", () => ({
  useDbApprovalStream: (onChange: () => void) => { signal = onChange },
}))

const item = (id: string, overrides: Partial<ApprovalItem> = {}): ApprovalItem => ({
  id,
  name: `request ${id}`,
  reason: `because ${id}`,
  createdAt: new Date().toISOString(),
  details: <p>details {id}</p>,
  approve: vi.fn(async () => {}),
  deny: vi.fn(async () => {}),
  ...overrides,
})

/** A source whose queue the test changes by hand. */
function fakeSource(id: string, label: string, page?: string) {
  const queue: { items: ApprovalItem[]; allowances: ApprovalAllowance[] } = { items: [], allowances: [] }
  const source: ApprovalSource = { id, label, page, load: vi.fn(async () => ({ items: [...queue.items], allowances: [...queue.allowances] })) }
  return { queue, source }
}

function OpenButton() {
  const { waiting, show } = useApprovalDialog("api")
  return <button onClick={show}>open {waiting}</button>
}

let api: ReturnType<typeof fakeSource>
let db: ReturnType<typeof fakeSource>
let sources: ApprovalSource[]

const mount = async () => {
  const ui = () => (
    <ApprovalProvider sources={sources}>
      <input aria-label="page editor" />
      <OpenButton />
    </ApprovalProvider>
  )
  const view = render(ui())
  await waitFor(() => expect(db.source.load).toHaveBeenCalled())
  return { rerender: () => view.rerender(ui()) }
}
const change = () => act(async () => signal())
const entry = (name: string) => screen.getByRole("listitem", { name })

beforeEach(() => {
  pathname = "/dashboard/databases"
  api = fakeSource("api", "Apiker")
  db = fakeSource("db", "Database", "/dashboard/approvals")
  sources = [api.source, db.source]
})
afterEach(() => vi.clearAllMocks())

describe("ApprovalProvider", () => {
  it("opens on any page for a new request and lists every source", async () => {
    await mount()
    expect(screen.queryByRole("dialog")).toBeNull()

    api.queue.items = [item("a")]
    db.queue.items = [item("b")]
    await change()

    expect(within(entry("request a")).getByText("Apiker")).toBeTruthy()
    expect(within(entry("request b")).getByText("Database")).toBeTruthy()
  })

  it("puts the focus on the dialog itself, never on a button", async () => {
    await mount()
    screen.getByLabelText("page editor").focus()
    api.queue.items = [item("a")]
    await change()

    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole("dialog")))
  })

  it("answers through the source and leaves with the last request", async () => {
    const approve = vi.fn(async () => { api.queue.items = [] })
    api.queue.items = [item("a", {
      approve,
      choices: { label: "How long", options: [{ value: "0", label: "Once" }, { value: "5", label: "5 min" }] },
    })]
    await mount()
    fireEvent.click(within(await screen.findByRole("listitem", { name: "request a" })).getByRole("button", { name: "Approve" }))

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull())
    expect(approve).toHaveBeenCalledWith("0")
  })

  it("treats closing as later: only a new request opens it again", async () => {
    const first = item("a")
    api.queue.items = [first]
    await mount()
    fireEvent.click(await screen.findByRole("button", { name: "Close" }))
    await change()
    expect(screen.queryByRole("dialog")).toBeNull()
    expect(first.deny).not.toHaveBeenCalled()

    db.queue.items = [item("b")]
    await change()
    expect(entry("request a")).toBeTruthy()
    expect(entry("request b")).toBeTruthy()
  })

  it("does not pop up on the page that already lists the source", async () => {
    pathname = "/dashboard/approvals"
    const view = await mount()
    db.queue.items = [item("b")]
    await change()
    expect(screen.queryByRole("dialog")).toBeNull()

    // Already seen there, so leaving the page does not raise it either.
    pathname = "/dashboard/databases"
    view.rerender()
    await change()
    expect(screen.queryByRole("dialog")).toBeNull()

    db.queue.items = [item("b"), item("c")]
    await change()
    expect(screen.getByRole("dialog")).toBeTruthy()
  })

  it("keeps a failed answer on screen even when the request is gone", async () => {
    api.queue.items = [item("a", {
      approve: vi.fn(async () => { api.queue.items = []; throw new Error("Request expired") }),
    })]
    await mount()
    fireEvent.click(await screen.findByRole("button", { name: "Approve" }))

    expect((await screen.findByRole("alert")).textContent).toBe("Request expired")
    expect(await screen.findByText("Nothing is waiting.")).toBeTruthy()
  })

  it("still shows one source when another fails to load", async () => {
    vi.mocked(api.source.load).mockRejectedValue(new Error("down"))
    db.queue.items = [item("b")]
    await mount()
    expect(await screen.findByRole("listitem", { name: "request b" })).toBeTruthy()
  })

  it("ignores an older answer that arrives after a newer one", async () => {
    await mount()
    let finishSlow: (queue: { items: ApprovalItem[]; allowances: [] }) => void = () => {}
    vi.mocked(api.source.load).mockImplementationOnce(() => new Promise((resolve) => { finishSlow = resolve }))
    await change()
    await change()
    await act(async () => finishSlow({ items: [item("gone")], allowances: [] }))
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it("opens by hand with the standing permissions and can stop one", async () => {
    const revoke = vi.fn(async () => {})
    api.queue.allowances = [{ id: "m", name: "Orders", scope: "POST", expiresAt: new Date(Date.now() + 240_000).toISOString(), revoke }]
    await mount()
    fireEvent.click(screen.getByRole("button", { name: "open 0" }))
    fireEvent.click(await screen.findByRole("button", { name: "Stop" }))
    await waitFor(() => expect(revoke).toHaveBeenCalled())
    expect(screen.getByRole("dialog")).toBeTruthy()
  })
})
