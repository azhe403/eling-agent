import { act, fireEvent, render, screen, waitFor } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { AuditTrailList } from "./AuditTrailList"

const navigation = vi.hoisted(() => ({
  replace: vi.fn(),
  search: "",
}))

const live = vi.hoisted(() => ({
  onEvent: null as null | (() => void),
}))

const picker = vi.hoisted(() => ({
  props: null as null | { from: string | null; to: string | null; onChange: (from: string | null, to: string | null) => void },
}))

vi.mock("next/navigation", () => ({
  usePathname: () => "/dashboard/audit-trail",
  useRouter: () => ({ replace: navigation.replace }),
  useSearchParams: () => new URLSearchParams(navigation.search),
}))

vi.mock("@/hooks/use-memories-sse", () => ({
  useMemoriesSse: (onEvent: () => void) => {
    live.onEvent = onEvent
    return { status: "connected" }
  },
}))

// The header needs the sidebar provider; the list's tests only need its children.
vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ children }: { children: React.ReactNode }) => <header>{children}</header>,
}))

vi.mock("@/hooks/use-backend-recovery", () => ({
  useBackendRecovery: () => undefined,
}))

// The real picker is a Popover; the list only owns what it passes in and gets back.
vi.mock("@/components/ui/date-range-picker", () => ({
  DateRangePicker: (props: { from: string | null; to: string | null; onChange: (from: string | null, to: string | null) => void }) => {
    picker.props = props
    return <div data-testid="picker" />
  },
}))

const apiFetch = vi.hoisted(() => vi.fn())
vi.mock("@/lib/api", () => ({ apiFetch }))

const emptyPage = (nextCursor: string | null = null) => ({ items: [], nextCursor, from: "", to: "", limit: 50 })

const requestedUrls = (path: string) =>
  apiFetch.mock.calls
    .map(([url]) => String(url))
    .filter((url) => url.startsWith(path))
    .map((url) => new URL(url, "http://localhost").searchParams)

const lastParams = (path: string) => {
  const all = requestedUrls(path)
  return all[all.length - 1]
}

beforeEach(() => {
  navigation.replace.mockReset()
  navigation.search = ""
  apiFetch.mockReset()
  apiFetch.mockResolvedValue(emptyPage())
  live.onEvent = null
  picker.props = null
  vi.useFakeTimers({ toFake: ["Date"] })
  vi.setSystemTime(new Date("2026-12-25T10:00:00.000Z"))
})

afterEach(() => {
  vi.useRealTimers()
})

describe("AuditTrailList date range", () => {
  it("writes both ends of a picked range in one URL update", () => {
    navigation.search = "trail=changes"
    render(<AuditTrailList />)

    act(() => {
      picker.props?.onChange("2026-12-01T00:00:00.000Z", "2026-12-10T23:59:59.999Z")
    })

    expect(navigation.replace).toHaveBeenCalledTimes(1)
    const url = new URL(navigation.replace.mock.calls[0][0], "http://localhost")
    expect(url.searchParams.get("trail")).toBe("changes")
    expect(url.searchParams.get("from")).toBe("2026-12-01T00:00:00.000Z")
    expect(url.searchParams.get("to")).toBe("2026-12-10T23:59:59.999Z")
  })

  it("removes both ends when the range is cleared", () => {
    navigation.search = "from=2026-12-01T00%3A00%3A00.000Z&to=2026-12-10T23%3A59%3A59.999Z"
    render(<AuditTrailList />)

    act(() => {
      picker.props?.onChange(null, null)
    })

    expect(navigation.replace).toHaveBeenCalledTimes(1)
    const url = new URL(navigation.replace.mock.calls[0][0], "http://localhost")
    expect(url.searchParams.has("from")).toBe(false)
    expect(url.searchParams.has("to")).toBe(false)
  })
})

describe("AuditTrailList trail buttons", () => {
  it("does nothing when the active trail is clicked", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    fireEvent.click(screen.getByRole("button", { name: "All" }))

    expect(navigation.replace).not.toHaveBeenCalled()
    expect(screen.getByRole<HTMLButtonElement>("button", { name: /refresh/i }).disabled).toBe(false)
  })
})

describe("AuditTrailList reset", () => {
  it("is hidden on the default view", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    expect(screen.queryByRole("button", { name: "Reset filters" })).toBeNull()
  })

  it("is shown when a filter is set", async () => {
    navigation.search = "actor=alice"
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    const reset = screen.getByRole("button", { name: "Reset filters" })
    // The accessible name carries the visible caption too.
    expect(reset.textContent).toBe("Reset")
  })

  it("clears all five params in one URL update and keeps unrelated params", async () => {
    navigation.search = "trail=access&actor=alice&action=memory_save&from=2026-12-01T00%3A00%3A00.000Z&to=2026-12-10T23%3A59%3A59.999Z&keep=1"
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/access")).toHaveLength(1))

    fireEvent.click(screen.getByRole("button", { name: "Reset filters" }))

    expect(navigation.replace).toHaveBeenCalledTimes(1)
    const url = new URL(navigation.replace.mock.calls[0][0], "http://localhost")
    for (const key of ["trail", "actor", "action", "from", "to"]) expect(url.searchParams.has(key)).toBe(false)
    expect(url.searchParams.get("keep")).toBe("1")
  })

  it("does not leave loading set when the reset changes no request", async () => {
    navigation.search = "trail=all"
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))
    const before = apiFetch.mock.calls.length

    fireEvent.click(screen.getByRole("button", { name: "Reset filters" }))

    expect(navigation.replace).toHaveBeenCalledTimes(1)
    expect(apiFetch.mock.calls.length).toBe(before)
    expect(screen.getByRole<HTMLButtonElement>("button", { name: /refresh/i }).disabled).toBe(false)
  })
})

describe("AuditTrailList upper bound", () => {
  it("uses the load time as the upper bound when the URL has no to", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    expect(lastParams("/api/audit/changes").get("to")).toBe("2026-12-25T10:00:00.000Z")
    // The picker shows the time the page opened; the request above uses the load time.
    expect(picker.props?.to).toBe("2026-12-25T10:00:00.000Z")
  })

  it("moves the upper bound forward on each live reload", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T11:30:00.000Z"))
    })
    act(() => {
      live.onEvent?.()
    })

    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(2), { timeout: 3000 })
    expect(lastParams("/api/audit/changes").get("to")).toBe("2026-12-25T11:30:00.000Z")
  })

  it("moves the upper bound forward on Refresh", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T12:00:00.000Z"))
    })
    fireEvent.click(screen.getByRole("button", { name: /refresh/i }))

    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(2))
    expect(lastParams("/api/audit/changes").get("to")).toBe("2026-12-25T12:00:00.000Z")
  })

  it("keeps the picker's display value out of the requests", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T12:00:00.000Z"))
    })
    fireEvent.click(screen.getByRole("button", { name: /refresh/i }))

    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(2))
    expect(lastParams("/api/audit/changes").get("to")).toBe("2026-12-25T12:00:00.000Z")
    expect(picker.props?.to).toBe("2026-12-25T10:00:00.000Z")
  })

  it("keeps an explicit to exactly as the URL gives it", async () => {
    navigation.search = "to=2026-12-20T23%3A59%3A59.999Z"
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T12:00:00.000Z"))
    })
    fireEvent.click(screen.getByRole("button", { name: /refresh/i }))

    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(2))
    expect(lastParams("/api/audit/changes").get("to")).toBe("2026-12-20T23:59:59.999Z")
    expect(picker.props?.to).toBe("2026-12-20T23:59:59.999Z")
  })

  it("keeps the first page's upper bound when loading more", async () => {
    apiFetch.mockImplementation(async (url: string) =>
      url.startsWith("/api/audit/changes") && !url.includes("cursor=")
        ? emptyPage("cursor-1")
        : emptyPage(),
    )
    render(<AuditTrailList />)
    const loadMore = await screen.findByRole("button", { name: "Load more" })

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T13:00:00.000Z"))
    })
    fireEvent.click(loadMore)

    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(2))
    const more = lastParams("/api/audit/changes")
    expect(more.get("cursor")).toBe("cursor-1")
    expect(more.get("to")).toBe("2026-12-25T10:00:00.000Z")
  })

  it("sends the current upper bound with the filter suggestions request", async () => {
    render(<AuditTrailList />)
    await waitFor(() => expect(requestedUrls("/api/audit/changes")).toHaveLength(1))

    act(() => {
      vi.setSystemTime(new Date("2026-12-25T14:00:00.000Z"))
    })
    const actor = screen.getByRole("combobox", { name: "Actor filter" })
    fireEvent.mouseDown(actor)
    fireEvent.click(actor)

    await waitFor(() => expect(requestedUrls("/api/audit/filters")).toHaveLength(1))
    expect(requestedUrls("/api/audit/filters")[0].get("to")).toBe("2026-12-25T14:00:00.000Z")
  })
})
