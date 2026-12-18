import { act, fireEvent, render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { workspaceName } from "./job-sorting"
import { ShellJobsCard } from "./ShellJobsCard"

const apiFetch = vi.hoisted(() => vi.fn())

vi.mock("@/lib/api", () => ({
  apiFetch,
  ApiError: class ApiError extends Error {},
}))

// The page keeps its sort in the URL; a router stub that writes back into the
// search params lets a test follow the same loop the real router drives.
const nav = vi.hoisted(() => ({ search: "", replace: vi.fn() }))

vi.mock("next/navigation", () => ({
  useRouter: () => ({ replace: nav.replace, push: vi.fn() }),
  usePathname: () => "/dashboard/shell-jobs",
  useSearchParams: () => new URLSearchParams(nav.search),
}))

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ label }: { label: string }) => <div>{label}</div>,
}))

// Monaco touches the DOM and loads a worker, neither of which exists in jsdom.
// The fake keeps the two things the card depends on: the visible text and the
// at-bottom signal that drives auto scroll.
vi.mock("./LogEditor", () => ({
  LogEditor: ({ lines, onScroll, wordWrap }: { lines: readonly string[]; onScroll: (atBottom: boolean) => void; wordWrap?: "on" | "off" }) => (
    <pre
      data-testid="log-editor"
      data-wrap={wordWrap ?? "on"}
      onScroll={(event) =>
        onScroll(event.currentTarget.scrollHeight - event.currentTarget.scrollTop - event.currentTarget.clientHeight < 24)
      }
    >
      {lines.map((line) => String(line).replace(/\u001b\[[0-?]*[ -/]*[@-~]/g, "")).join("\n")}
    </pre>
  ),
}))

const jobs = [
  {
    id: "a",
    command: "npm run dev",
    workingDirectory: ".",
    pid: 4242,
    processStartTicks: 100,
    status: "Running",
    startedAt: "2026-11-30T00:00:00Z",
    finishedAt: null,
    exitCode: null,
    logPath: "/tmp/a.log",
    exitCodePath: "/tmp/a.exit",
    stopReason: null,
    tag: null as string | null,
    restartPolicy: "Off" as "Off" | "Always" | "UnlessStopped" | "OnFailure",
  },
]

let currentJobs: typeof jobs

/** One open log stream. It opens with the same two lines a real stream would send as its backlog. */
class FakeEventSource {
  static readonly CONNECTING = 0
  static readonly OPEN = 1
  static readonly CLOSED = 2
  static instances: FakeEventSource[] = []

  readyState = FakeEventSource.OPEN
  onmessage: ((event: MessageEvent<string>) => void) | null = null
  onerror: (() => void) | null = null
  private listeners = new Map<string, () => void>()

  constructor(readonly url: string) {
    FakeEventSource.instances.push(this)
    setTimeout(() => this.emit({ reset: true, lines: ["line 1", "line 2"], status: "Running" }), 0)
  }

  addEventListener(name: string, listener: () => void) {
    this.listeners.set(name, listener)
  }

  emit(frame: { reset: boolean; lines: string[]; status: string }) {
    if (this.readyState !== FakeEventSource.CLOSED) this.onmessage?.({ data: JSON.stringify(frame) } as MessageEvent<string>)
  }

  end() {
    this.listeners.get("end")?.()
  }

  close() {
    this.readyState = FakeEventSource.CLOSED
  }

  static get open() {
    return FakeEventSource.instances.filter((source) => source.readyState !== FakeEventSource.CLOSED)
  }
}

const logFetches = () => apiFetch.mock.calls.filter(([url]) => String(url).includes("/log")).length
function mockApi() {
  currentJobs = jobs.map((job) => ({ ...job }))
  apiFetch.mockImplementation((url: string, options?: RequestInit) => {
    if (url.startsWith("/api/shell/jobs") && !url.includes("/jobs/") && !options?.method) {
      return Promise.resolve(currentJobs)
    }
    if (url.startsWith("/api/shell/jobs/a/log")) {
      const status = currentJobs[0]?.status ?? "Running"
      return Promise.resolve({ jobId: "a", status, lines: ["line 1", "line 2"], truncated: false, nextOffset: 14 })
    }
    if (url === "/api/shell/jobs/a/stop") {
      currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
      return Promise.resolve({ ...jobs[0], status: "Stopped" })
    }
    if (url === "/api/shell/jobs/a" && options?.method === "DELETE") {
      return Promise.resolve({ ok: true })
    }
    const restartMatch = /^\/api\/shell\/jobs\/([^/]+)\/restart$/.exec(url)
    if (restartMatch && options?.method === "POST") {
      // The backend carries the old configuration over; the mock does the same
      // so the UI can show it on the new record.
      const source = currentJobs.find((job) => job.id === restartMatch[1]) ?? jobs[0]
      const rerun = { ...source, id: `rerun-${source.id}`, command: "npm run dev (rerun)", status: "Running" }
      currentJobs = [...currentJobs, rerun]
      return Promise.resolve(rerun)
    }
    if (url === "/api/shell/jobs/a/policy" && options?.method === "PUT") {
      const policy = JSON.parse(String(options.body)).policy
      currentJobs = currentJobs.map((job) => ({ ...job, restartPolicy: policy }))
      return Promise.resolve({ ...currentJobs[0] })
    }
    return Promise.reject(new Error(`unexpected request: ${options?.method ?? "GET"} ${url}`))
  })
}

async function flush() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0)
  })
}

async function selectJob(command = "npm run dev") {
  await flush()
  const row = screen.getByText(command)
  await act(async () => {
    row.click()
    await flush()
  })
}

describe("ShellJobsCard", () => {
  beforeEach(() => {
    vi.useFakeTimers()
    apiFetch.mockReset()
    nav.search = ""
    nav.replace.mockReset()
    nav.replace.mockImplementation((url: string) => {
      nav.search = url.split("?")[1] ?? ""
    })
    window.localStorage.clear()
    mockApi()
    FakeEventSource.instances = []
    vi.stubGlobal("EventSource", FakeEventSource)
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it("streams a running job's log, appends new lines, and reopens the stream on resume", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()
    const log = () => container.querySelector("pre")?.textContent

    expect(screen.getByText("PID 4242")).toBeDefined()
    expect(screen.getByText("Running")).toBeDefined()
    expect(FakeEventSource.open.map((source) => source.url)).toEqual(["/api/shell/jobs/a/stream?tail=200"])
    expect(logFetches()).toBe(0)
    expect(log()).toBe("line 1\nline 2")

    await act(async () => {
      FakeEventSource.open[0].emit({ reset: false, lines: ["line 3", "line 4"], status: "Running" })
    })
    expect(log()).toBe("line 1\nline 2\nline 3\nline 4")

    await act(async () => {
      screen.getByRole("switch", { name: "Pause" }).click()
    })
    expect(FakeEventSource.open).toHaveLength(0)

    await act(async () => {
      screen.getByRole("switch", { name: "Pause" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(FakeEventSource.open).toHaveLength(1)
    expect(log()).toBe("line 1\nline 2")
  })

  it("keeps only the newest lines when a stream appends past the cap", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      FakeEventSource.open[0].emit({ reset: false, lines: Array.from({ length: 2_500 }, (_, i) => `n${i}`), status: "Running" })
    })

    const lines = container.querySelector("pre")!.textContent!.split("\n")
    expect(lines).toHaveLength(2_000)
    expect(lines.at(-1)).toBe("n2499")
  })

  it("closes the stream and loads the final log once when the job finishes", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    expect(FakeEventSource.open).toHaveLength(1)

    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_100)
    })

    expect(FakeEventSource.open).toHaveLength(0)
    expect(FakeEventSource.instances).toHaveLength(1)
    expect(logFetches()).toBe(1)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5_000)
    })
    expect(logFetches()).toBe(1)
  })

  it("loads a finished job's log once and never opens a stream for it", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    const { container } = render(<ShellJobsCard />)
    await selectJob()

    expect(FakeEventSource.instances).toHaveLength(0)
    expect(logFetches()).toBe(1)
    expect(container.querySelector("pre")?.textContent).toBe("line 1\nline 2")
  })

  it("refreshes the list when the stream reports the end", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    const before = apiFetch.mock.calls.filter(([url]) => url === "/api/shell/jobs").length

    await act(async () => {
      FakeEventSource.open[0].end()
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(FakeEventSource.open).toHaveLength(0)
    expect(apiFetch.mock.calls.filter(([url]) => url === "/api/shell/jobs").length).toBeGreaterThan(before)
  })
  it("stops and forgets a job with the expected HTTP methods", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Stop" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/stop", expect.objectContaining({ method: "POST" }))

    await act(async () => {
      screen.getByRole("button", { name: "Forget" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a", expect.objectContaining({ method: "DELETE" }))
  })

  it("shows a job's tag and finds the job by it", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, tag: "nightly" }))
    render(<ShellJobsCard />)
    await flush()
    const search = screen.getByRole("searchbox", { name: "Search jobs" })

    expect(screen.getByText("nightly")).toBeDefined()
    // The tag badge carries its own icon, so it reads differently from the
    // auto-start badge next to it.
    expect(screen.getByTitle("nightly").querySelector("svg")).not.toBeNull()
    fireEvent.change(search, { target: { value: "nightly" } })
    expect(screen.getByText("npm run dev")).toBeDefined()
    fireEvent.change(search, { target: { value: "cargo" } })
    expect(screen.queryByText("npm run dev")).toBeNull()
  })

  it("filters the job list by command, PID or status", async () => {
    render(<ShellJobsCard />)
    await flush()
    const search = screen.getByRole("searchbox", { name: "Search jobs" })

    for (const query of ["NPM RUN", "4242", "running"]) {
      fireEvent.change(search, { target: { value: query } })
      expect(screen.getByText("npm run dev")).toBeDefined()
    }

    fireEvent.change(search, { target: { value: "cargo" } })
    expect(screen.queryByText("npm run dev")).toBeNull()
    expect(screen.getByText("No jobs match.")).toBeDefined()
  })

  it("shows only the log lines that match the search, with a count", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()
    const search = screen.getByRole("searchbox", { name: "Search log" })
    const log = () => container.querySelector("pre")?.textContent

    fireEvent.change(search, { target: { value: "LINE 2" } })
    expect(log()).toBe("line 2")
    expect(screen.getByText("1 of 2 lines")).toBeDefined()

    fireEvent.change(search, { target: { value: "" } })
    expect(log()).toBe("line 1\nline 2")
    expect(screen.queryByText("1 of 2 lines")).toBeNull()
  })

  it("turns auto scroll off when scrolled up, on at the bottom, and jumps down when switched on", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()
    const log = container.querySelector("pre")!
    // jsdom has no layout: give the viewer a 100px window over 500px of log.
    Object.defineProperty(log, "scrollHeight", { configurable: true, value: 500 })
    Object.defineProperty(log, "clientHeight", { configurable: true, value: 100 })
    const toggle = screen.getByRole("switch", { name: "Auto scroll" })
    const checked = () => toggle.getAttribute("aria-checked")
    expect(checked()).toBe("true")

    log.scrollTop = 50
    fireEvent.scroll(log)
    expect(checked()).toBe("false")
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000)
    })
    expect(log.scrollTop).toBe(50)

    log.scrollTop = 400
    fireEvent.scroll(log)
    expect(checked()).toBe("true")

    log.scrollTop = 50
    fireEvent.scroll(log)
    await act(async () => {
      toggle.click()
    })
    expect(checked()).toBe("true")
    // Monaco owns the jump to the newest line; see LogEditor.test for revealLine.
  })

  async function nextListPoll() {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_100)
    })
  }

  it("picks up added, changed and removed jobs without a reload", async () => {
    render(<ShellJobsCard />)
    await flush()

    currentJobs = [...currentJobs, { ...jobs[0], id: "b", command: "cargo watch", pid: 5151 }]
    await nextListPoll()
    expect(screen.getByText("cargo watch")).toBeDefined()

    currentJobs = currentJobs.map((job) => (job.id === "b" ? { ...job, status: "Lost" } : job))
    await nextListPoll()
    expect(screen.getByText("Lost")).toBeDefined()

    currentJobs = currentJobs.filter((job) => job.id !== "b")
    await nextListPoll()
    expect(screen.queryByText("cargo watch")).toBeNull()
  })

  it("drops the selection and its log when the selected job is removed elsewhere", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()

    currentJobs = []
    await nextListPoll()

    expect(screen.getByText("Select a job to see its log")).toBeDefined()
    expect(container.querySelector("pre")?.textContent).toBe("")
    expect(FakeEventSource.open).toHaveLength(0)
    await nextListPoll()
    expect(FakeEventSource.open).toHaveLength(0)
    expect(logFetches()).toBe(0)
  })

  it("keeps refreshing the list while the log stream is paused, and recovers after a failed poll", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    await act(async () => {
      screen.getByRole("switch", { name: "Pause" }).click()
    })

    const working = apiFetch.getMockImplementation()!
    apiFetch.mockImplementation(() => Promise.reject(new Error("Backend is down.")))
    await nextListPoll()
    expect(screen.getByRole("alert").textContent).toContain("Backend is down.")

    apiFetch.mockImplementation(working)
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    await nextListPoll()
    expect(screen.queryByRole("alert")).toBeNull()
    expect(screen.getByText("Exited")).toBeDefined()
  })

  it("shows the workspace folder of each job and nothing for a relative directory", async () => {
    apiFetch.mockImplementation((url: string) =>
      url === "/api/shell/jobs"
        ? Promise.resolve([
            { ...jobs[0], id: "w", command: "windows job", workingDirectory: "C:\\code\\alpha-app\\" },
            { ...jobs[0], id: "p", command: "posix job", workingDirectory: "/srv/beta-api" },
            { ...jobs[0], id: "r", command: "relative job", workingDirectory: "." },
          ])
        : Promise.resolve({}),
    )
    const { container } = render(<ShellJobsCard />)
    await flush()

    expect(screen.getByText("alpha-app")).toBeDefined()
    expect(screen.getByText("beta-api")).toBeDefined()
    expect(
      [...container.querySelectorAll('button[aria-pressed] [data-column="workspace"]')].map((cell) => cell.textContent),
    ).toEqual(["alpha-app", "beta-api", ""])
    expect(workspaceName("")).toBe("")
  })

  it("stacks the command, the workspace line and the facts line at a fixed row height", async () => {
    const longCommand = "mise exec -- dotnet watch --non-interactive --no-restore"
    currentJobs = currentJobs.map((job) => ({ ...job, command: longCommand, tag: "refs-local" }))
    const { container } = render(<ShellJobsCard />)
    await flush()

    const workspaceCell = container.querySelector('[data-column="workspace"]')!
    const row = workspaceCell.closest("[data-job-row]")!
    expect(row.className).toContain("min-h-16")
    expect(row.querySelector("button[aria-pressed]")!.className).toContain("overflow-hidden")

    // Line 1: the command, two wrapped lines at most, whole value in the tooltip.
    const command = row.querySelector(`[title="${longCommand}"]`)!
    expect(command.className).toContain("line-clamp-2")
    expect(command.className).toContain("break-words")
    expect(command.textContent).toBe(longCommand)

    // Line 2: the workspace, with the tag beside it. The tag is never cut:
    // the badge follows its content and the line wraps when it must.
    expect(workspaceCell.className).toContain("truncate")
    expect(workspaceCell.parentElement!.contains(screen.getByText("refs-local"))).toBe(true)
    expect(workspaceCell.parentElement!.className).toContain("flex-wrap")
    const tagBadge = screen.getByText("refs-local").parentElement!
    expect(tagBadge.className).not.toContain("truncate")
    expect(tagBadge.className).not.toContain("max-w")

    // Line 3: status, pid and start time. Long values wrap whole, never cut.
    const facts = screen.getByText("PID 4242").parentElement!
    expect(facts.className).toContain("flex-wrap")
    expect(screen.getByText("Running").className).toContain("bg-muted")
    const started = facts.lastElementChild!
    expect(started.className).toContain("tabular-nums")
    expect(started.className).toContain("whitespace-nowrap")
    expect(started.textContent).toBeTruthy()
  })

  const listUrls = () => apiFetch.mock.calls.map(([url]) => String(url)).filter((url) => url.startsWith("/api/shell/jobs?") || url === "/api/shell/jobs")

  it("leaves the order to the server: the default asks for no query and the rows keep the server order", async () => {
    apiFetch.mockImplementation((url: string) =>
      String(url).startsWith("/api/shell/jobs")
        ? Promise.resolve([
            { ...jobs[0], id: "x", command: "zulu" },
            { ...jobs[0], id: "y", command: "alpha" },
          ])
        : Promise.resolve({}),
    )
    const { container } = render(<ShellJobsCard />)
    await flush()

    expect(listUrls()).toEqual(["/api/shell/jobs"])
    // The client never re-sorts, so the order is exactly what the server sent.
    expect([...container.querySelectorAll("button[aria-pressed] .font-mono")].map((n) => n.textContent)).toEqual(["zulu", "alpha"])
    expect(screen.getByRole("button", { name: "Name" }).getAttribute("aria-pressed")).toBe("true")
  })

  it("picking a key or flipping the direction writes ?sort= and ?order= and refetches with them", async () => {
    nav.search = "sort=status&order=desc"
    render(<ShellJobsCard />)
    await flush()

    expect(listUrls()).toContain("/api/shell/jobs?sort=status&order=desc")
    expect(screen.getByRole("button", { name: "Status" }).getAttribute("aria-pressed")).toBe("true")
    expect(screen.getByRole("button", { name: "Sort ascending" })).toBeDefined()

    await act(async () => {
      screen.getByRole("button", { name: "Workspace" }).click()
    })
    expect(nav.replace).toHaveBeenLastCalledWith("/dashboard/shell-jobs?sort=workspace&order=desc", { scroll: false })

    await act(async () => {
      screen.getByRole("button", { name: "Sort ascending" }).click()
    })
    // Ascending is the default, so it is omitted from the URL.
    expect(nav.replace).toHaveBeenLastCalledWith("/dashboard/shell-jobs?sort=workspace", { scroll: false })
  })

  it("an unknown sort or order in the URL falls back to the default instead of failing", async () => {
    nav.search = "sort=pid&order=sideways"
    render(<ShellJobsCard />)
    await flush()

    expect(listUrls()).toEqual(["/api/shell/jobs"])
    expect(screen.getByRole("button", { name: "Name" }).getAttribute("aria-pressed")).toBe("true")
  })

  it("returning to the default pair clears the URL params so a shared link stays clean", async () => {
    nav.search = "sort=status"
    render(<ShellJobsCard />)
    await flush()

    await act(async () => {
      screen.getByRole("button", { name: "Name" }).click()
    })
    expect(nav.replace).toHaveBeenLastCalledWith("/dashboard/shell-jobs", { scroll: false })
  })
  it("resumes the saved sort even when the address carries another param", async () => {
    window.localStorage.setItem("eling:shell-jobs:sort", "status")
    window.localStorage.setItem("eling:shell-jobs:order", "desc")
    nav.search = "workspace=%2Fworkspace%2Fbbone"

    render(<ShellJobsCard />)
    await flush()

    expect(listUrls()).toContain("/api/shell/jobs?sort=status&order=desc")
    expect(screen.getByRole("button", { name: "Status" }).getAttribute("aria-pressed")).toBe("true")
  })

  it("on a bare address it resumes the saved pair, and the URL wins over it", async () => {
    window.localStorage.setItem("eling:shell-jobs:sort", "workspace")
    window.localStorage.setItem("eling:shell-jobs:order", "desc")
    const bare = render(<ShellJobsCard />)
    await flush()
    expect(listUrls()).toContain("/api/shell/jobs?sort=workspace&order=desc")
    bare.unmount()

    apiFetch.mockClear()
    nav.search = "sort=started"
    render(<ShellJobsCard />)
    await flush()
    // The URL wins where it carries a value; the missing order resumes.
    expect(listUrls()[0]).toBe("/api/shell/jobs?sort=started&order=desc")
  })
  it("renders an inline error for an unknown finished job instead of a toast", async () => {
    apiFetch.mockImplementation((url: string, options?: RequestInit) => {
      if (url === "/api/shell/jobs" && !options?.method) {
        return Promise.resolve([{ ...jobs[0], id: "missing", command: "missing job", status: "Exited" }])
      }
      if (String(url).startsWith("/api/shell/jobs/missing/log")) {
        return Promise.reject(new Error("Unknown job missing."))
      }
      return Promise.resolve({})
    })

    render(<ShellJobsCard />)
    await selectJob("missing job")

    expect(screen.getByRole("alert").textContent).toContain("Unknown job missing.")
  })

  it("says so when the log stream closes for good", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      const source = FakeEventSource.open[0]
      source.readyState = FakeEventSource.CLOSED
      source.onerror?.()
    })

    expect(screen.getByRole("alert").textContent).toContain("The log stream was closed.")
  })

  it("shows `Shell Jobs` as the card title, not `Background shell jobs`", async () => {
    render(<ShellJobsCard />)
    await flush()

    expect(screen.getByText("Shell Jobs")).toBeDefined()
    expect(screen.queryByText("Background shell jobs")).toBeNull()
  })

  it("a selected non-running job enables Start and Restart, disables Stop", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    render(<ShellJobsCard />)
    await selectJob()

    expect(screen.getByRole("button", { name: "Start" })).toHaveProperty("disabled", false)
    expect(screen.getByRole("button", { name: "Restart" })).toHaveProperty("disabled", false)
    expect(screen.getByRole("button", { name: "Stop" })).toHaveProperty("disabled", true)
  })

  it("a selected running job enables Stop and Restart, disables Start", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    expect(screen.getByRole("button", { name: "Stop" })).toHaveProperty("disabled", false)
    expect(screen.getByRole("button", { name: "Start" })).toHaveProperty("disabled", true)
    expect(screen.getByRole("button", { name: "Restart" })).toHaveProperty("disabled", false)
  })

  it("Restart on a running job says the process is stopped first and sends the request", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    expect(screen.getByRole("alertdialog").textContent).toContain("The running process is stopped first.")

    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.objectContaining({ method: "POST" }))
  })

  it("Start opens confirmation; Cancel does not call restart; Confirm calls /api/shell/jobs/a/restart", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Start" }).click()
    })
    expect(screen.getByRole("alertdialog").textContent).toContain("side effects can repeat")

    await act(async () => {
      screen.getByRole("button", { name: "Cancel" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).not.toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.anything())

    await act(async () => {
      screen.getByRole("button", { name: "Start" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.objectContaining({ method: "POST" }))
  })

  it("Restart opens confirmation; Cancel does not call restart; Confirm calls /api/shell/jobs/a/restart", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    expect(screen.getByRole("alertdialog").textContent).toContain("side effects can repeat")

    await act(async () => {
      screen.getByRole("button", { name: "Cancel" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).not.toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.anything())

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.objectContaining({ method: "POST" }))
  })

  it("Stop calls existing /api/shell/jobs/a/stop", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Stop" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/stop", expect.objectContaining({ method: "POST" }))
  })

  it("mutation in flight disables controls", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    render(<ShellJobsCard />)
    await selectJob()

    let release: (value: unknown) => void = () => {}
    apiFetch.mockImplementation((url: string, options?: RequestInit) => {
      if (url === "/api/shell/jobs/a/restart" && options?.method === "POST") {
        return new Promise((resolve) => { release = resolve })
      }
      if (url === "/api/shell/jobs" && !options?.method) return Promise.resolve(currentJobs)
      return Promise.resolve({})
    })

    await act(async () => {
      screen.getByRole("button", { name: "Start" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
    })

    expect(screen.getByRole("button", { name: "Start" })).toHaveProperty("disabled", true)
    expect(screen.getByRole("button", { name: "Restart" })).toHaveProperty("disabled", true)
    expect(screen.getByRole("button", { name: "Stop" })).toHaveProperty("disabled", true)

    await act(async () => {
      release({ ...jobs[0], id: "a2", status: "Running" })
      await vi.advanceTimersByTimeAsync(0)
    })
  })

  it("shows a coloured CLI log as plain text, and searches the text the reader sees", async () => {
    const esc = String.fromCharCode(27)
    const coloured = [`${esc}[0;92mWails CLI${esc}[0m ${esc}[0;31mv2.17.0${esc}[0m`, `${esc}[90mCompiling frontend: ${esc}[0mDone.`]
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    apiFetch.mockImplementation((url: string) => {
      if (String(url).startsWith("/api/shell/jobs/a/log")) {
        return Promise.resolve({ jobId: "a", status: "Exited", lines: coloured, truncated: false, nextOffset: 0 })
      }
      return String(url).startsWith("/api/shell/jobs") ? Promise.resolve(currentJobs) : Promise.resolve({})
    })
    const { container } = render(<ShellJobsCard />)
    await selectJob()

    expect(container.querySelector("pre")?.textContent).toBe("Wails CLI v2.17.0\nCompiling frontend: Done.")

    fireEvent.change(screen.getByRole("searchbox", { name: "Search log" }), { target: { value: "wails cli v2" } })
    expect(container.querySelector("pre")?.textContent).toBe("Wails CLI v2.17.0")
    expect(screen.getByText("1 of 2 lines")).toBeDefined()
  })

  it("persists line wrap and passes it to the editor", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    const editor = () => screen.getByTestId("log-editor")

    expect(editor().getAttribute("data-wrap")).toBe("on")

    await act(async () => {
      screen.getByRole("switch", { name: "Line wrap" }).click()
    })
    expect(editor().getAttribute("data-wrap")).toBe("off")
    expect(window.localStorage.getItem("eling:shell-jobs:wrap")).toBe("off")
    expect(nav.replace.mock.calls.at(-1)?.[0]).toContain("wrap=off")

    await act(async () => {
      screen.getByRole("switch", { name: "Line wrap" }).click()
    })
    expect(editor().getAttribute("data-wrap")).toBe("on")
    expect(window.localStorage.getItem("eling:shell-jobs:wrap")).toBeNull()
  })

  it("backs off while the list keeps failing and clears the banner on the first success", async () => {
    const listCalls = () => apiFetch.mock.calls.filter(([url]) => url === "/api/shell/jobs").length
    apiFetch.mockImplementation(() => Promise.reject(new Error("Backend is down.")))
    render(<ShellJobsCard />)
    await flush()
    expect(listCalls()).toBe(1)
    expect(screen.getByRole("alert").textContent).toContain("Backend is down.")

    // 2s, 5s, 10s, then the 30s ceiling.
    for (const delay of [2_000, 5_000, 10_000, 30_000]) {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(delay)
      })
    }
    expect(listCalls()).toBe(5)

    mockApi()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(30_000)
    })
    expect(screen.queryByRole("alert")).toBeNull()
    expect(screen.getByText("npm run dev")).toBeDefined()
  })

  it("stops retrying while the page is hidden and retries as soon as it is visible", async () => {
    let visibility: DocumentVisibilityState = "hidden"
    Object.defineProperty(document, "visibilityState", { configurable: true, get: () => visibility })
    try {
      apiFetch.mockImplementation(() => Promise.reject(new Error("Backend is down.")))
      render(<ShellJobsCard />)
      await flush()
      const calls = () => apiFetch.mock.calls.length
      expect(calls()).toBe(1)

      await act(async () => {
        await vi.advanceTimersByTimeAsync(40_000)
      })
      expect(calls()).toBe(1)

      visibility = "visible"
      await act(async () => {
        document.dispatchEvent(new Event("visibilitychange"))
        await vi.advanceTimersByTimeAsync(0)
      })
      expect(calls()).toBe(2)
    } finally {
      delete (document as unknown as Record<string, unknown>).visibilityState
    }
  })

  it("keeps the first error message while the outage continues", async () => {
    apiFetch.mockImplementation(() => Promise.reject(new Error("Backend is down.")))
    render(<ShellJobsCard />)
    await flush()
    expect(screen.getByRole("alert").textContent).toContain("Backend is down.")

    // A different transport error must not rewrite the banner mid-outage.
    apiFetch.mockImplementation(() => Promise.reject(new Error("Timeout.")))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000)
    })
    expect(screen.getByRole("alert").textContent).toContain("Backend is down.")
    expect(screen.getByRole("alert").textContent).not.toContain("Timeout.")

    // After a success the next outage starts with a fresh message.
    mockApi()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5_000)
    })
    expect(screen.queryByRole("alert")).toBeNull()

    apiFetch.mockImplementation(() => Promise.reject(new Error("Timeout.")))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000)
    })
    expect(screen.getByRole("alert").textContent).toContain("Timeout.")
  })

  it("acts on a job from its row without selecting it", async () => {
    render(<ShellJobsCard />)
    await flush()
    expect(screen.getByText("Select a job to see its log")).toBeDefined()

    await act(async () => {
      screen.getByRole("button", { name: "Stop a" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/stop", expect.objectContaining({ method: "POST" }))
    // The click did not open the job: still no selection, no log read.
    expect(screen.getByText("Select a job to see its log")).toBeDefined()
    expect(logFetches()).toBe(0)
  })

  it("starts a stopped job from its row through the same confirmation", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    render(<ShellJobsCard />)
    await flush()

    // Running hides Forget; a stopped row offers Start instead of Stop.
    expect(screen.queryByRole("button", { name: "Stop a" })).toBeNull()
    expect(screen.queryByRole("button", { name: "Forget a" })).not.toBeNull()
    await act(async () => {
      screen.getByRole("button", { name: "Start a" }).click()
    })
    expect(screen.getByRole("alertdialog").textContent).toContain("side effects can repeat")

    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.objectContaining({ method: "POST" }))
  })

  it("shows a row action failure inline", async () => {
    render(<ShellJobsCard />)
    await flush()
    apiFetch.mockImplementation((url: string) =>
      url === "/api/shell/jobs/a/stop" ? Promise.reject(new Error("Stop failed.")) : Promise.resolve(currentJobs),
    )

    await act(async () => {
      screen.getByRole("button", { name: "Stop a" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.getByRole("alert").textContent).toContain("Stop failed.")
  })

  it("resizes the job list from the separator, with keyboard and a reset", async () => {
    render(<ShellJobsCard />)
    await flush()
    const handle = screen.getByRole("separator", { name: "Resize job list" })
    expect(handle.getAttribute("aria-orientation")).toBe("vertical")
    expect(handle.getAttribute("tabindex")).toBe("0")
    expect(handle.getAttribute("aria-valuenow")).toBe("420")

    fireEvent.keyDown(handle, { key: "ArrowRight" })
    expect(handle.getAttribute("aria-valuenow")).toBe("436")
    fireEvent.keyDown(handle, { key: "ArrowLeft" })
    fireEvent.keyDown(handle, { key: "ArrowLeft" })
    expect(handle.getAttribute("aria-valuenow")).toBe("404")

    fireEvent.doubleClick(handle)
    expect(handle.getAttribute("aria-valuenow")).toBe("420")
  })

  it("stops asking for restart after Don't ask again, and the toolbar re-enables it", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    const restartCalls = () =>
      apiFetch.mock.calls.filter(([url]) => String(url).endsWith("/restart")).length

    // The dialog asks by default.
    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    expect(screen.getByRole("alertdialog")).toBeDefined()

    await act(async () => {
      screen.getByRole("checkbox", { name: "Don't ask again for restart" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(restartCalls()).toBe(1)
    expect(window.localStorage.getItem("eling:shell-jobs:ask-restart")).toBe("off")

    // The next Restart runs exactly like Confirm: no dialog.
    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })
    expect(screen.queryByRole("alertdialog")).toBeNull()
    expect(restartCalls()).toBe(2)

    // The toolbar toggle is the way back, so the choice is never a trap.
    await act(async () => {
      screen.getByRole("button", { name: "Ask before restart" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    expect(screen.getByRole("alertdialog")).toBeDefined()
  })

  it("resumes a saved Don't ask again preference on mount", async () => {
    window.localStorage.setItem("eling:shell-jobs:ask-restart", "off")
    render(<ShellJobsCard />)
    await selectJob()

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.queryByRole("alertdialog")).toBeNull()
    expect(apiFetch).toHaveBeenCalledWith("/api/shell/jobs/a/restart", expect.objectContaining({ method: "POST" }))
  })

  it("follows the rerun so the policy dropdown shows the inherited policy", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, restartPolicy: "Always" }))
    render(<ShellJobsCard />)
    await selectJob()

    const autoScroll = () => screen.getByRole("switch", { name: "Auto scroll" })
    await act(async () => {
      autoScroll().click()
    })
    expect(autoScroll().getAttribute("aria-checked")).toBe("false")

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })

    // The new record is the selection, the dropdown reads its policy, its log
    // is the one streaming, and following starts again from the newest line.
    expect(screen.getAllByText("npm run dev (rerun)").length).toBeGreaterThan(0)
    const policy = screen.getByRole("combobox", { name: "Restart policy" })
    expect(policy).toHaveProperty("disabled", false)
    expect(policy.textContent).toContain("Always")
    expect(FakeEventSource.open.map((source) => source.url)).toContain("/api/shell/jobs/rerun-a/stream?tail=200")
    expect(autoScroll().getAttribute("aria-checked")).toBe("true")
  })

  it("gives the selected command its own line above the control row", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    const search = screen.getByRole("searchbox", { name: "Search log" })
    const controls = search.parentElement!
    const commandLine = controls.previousElementSibling as HTMLElement

    expect(commandLine.textContent).toContain("npm run dev")
    const command = commandLine.querySelector(".font-mono.truncate")!
    expect(command.getAttribute("title")).toBe("npm run dev")

    // The search keeps working and no longer shares the command's line.
    expect(commandLine.contains(search)).toBe(false)
    fireEvent.change(search, { target: { value: "line 2" } })
    expect(screen.getByText("1 of 2 lines")).toBeDefined()
  })

  it("shows a log health badge only in the detail header, without touching the job status", async () => {
    const { container } = render(<ShellJobsCard />)
    await selectJob()

    expect(screen.queryByText("log: build error")).toBeNull()
    await act(async () => {
      FakeEventSource.open[0].emit({
        reset: false,
        lines: ["error CS0246: missing type", "dotnet watch ⚠ Fix the error to continue or press Ctrl+C to exit"],
        status: "Running",
      })
    })

    // One indicator, in the detail header: a per-row badge would mean reading
    // every job's tail all the time.
    expect(screen.getAllByText("log: build error")).toHaveLength(1)
    expect(container.querySelector("[data-job-row]")!.textContent).not.toContain("log: build error")
    expect(screen.getByText("log: build error").getAttribute("title")).toContain("Fix the error")
    // The badge is about the log: the process status is untouched.
    expect(screen.getAllByText("Running").length).toBeGreaterThan(0)

    await act(async () => {
      FakeEventSource.open[0].emit({ reset: false, lines: ["Unhandled exception. System.Exception: boom"], status: "Running" })
    })
    expect(screen.getAllByText("log: exception")).toHaveLength(1)

    await act(async () => {
      FakeEventSource.open[0].emit({ reset: false, lines: ["Build succeeded."], status: "Running" })
    })
    expect(screen.queryByText(/log: (build error|exception)/)).toBeNull()
  })

  it("probes a job's local port instead of guessing from the log", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, command: "node server.js --port 4427" }))
    const fetchMock = vi.fn((url: string) =>
      String(url).endsWith("/hc")
        ? Promise.resolve(new Response(null, { status: 404 }))
        : String(url).endsWith("/health")
          ? Promise.resolve(new Response(null, { status: 200 }))
          : Promise.reject(new Error("down")),
    )
    vi.stubGlobal("fetch", fetchMock)
    try {
      render(<ShellJobsCard />)
      await selectJob("node server.js --port 4427")
      await flush()

      expect(screen.getAllByText("health: ok /health").length).toBeGreaterThan(0)
      expect(fetchMock).toHaveBeenCalledWith("http://127.0.0.1:4427/hc", expect.objectContaining({ cache: "no-store" }))
    } finally {
      vi.unstubAllGlobals()
    }
  })

  describe("workspace scope", () => {
    const eling = "C:\\work\\eling-agent"
    const bbone = "C:\\work\\bbone-rbac-mgmt-go"
    const scoped = [
      { ...jobs[0], id: "e", command: "pnpm dev", workingDirectory: eling, status: "Stopped" },
      { ...jobs[0], id: "w", command: "wails dev", workingDirectory: bbone, status: "Stopped" },
    ]

    const serve = () =>
      apiFetch.mockImplementation((url: string) =>
        String(url).startsWith("/api/shell/jobs") ? Promise.resolve(scoped) : Promise.resolve({}),
      )

    it("shows every job under All workspaces", async () => {
      serve()
      render(<ShellJobsCard workspaceSelection={{ kind: "all" }} />)
      await flush()

      expect(screen.getByText("pnpm dev")).toBeDefined()
      expect(screen.getByText("wails dev")).toBeDefined()
    })

    it("keeps only the jobs whose directory is inside the selected workspace", async () => {
      serve()
      render(<ShellJobsCard workspaceSelection={{ kind: "workspaces", roots: [bbone] }} />)
      await flush()

      expect(screen.getByText("wails dev")).toBeDefined()
      expect(screen.queryByText("pnpm dev")).toBeNull()
    })

    it("says so when the selected workspace has no jobs, instead of claiming there are none at all", async () => {
      serve()
      render(<ShellJobsCard workspaceSelection={{ kind: "workspaces", roots: ["C:\\work\\other"] }} />)
      await flush()

      expect(screen.getByText("No jobs in the selected workspaces.")).toBeDefined()
      expect(screen.queryByText(/No jobs yet/)).toBeNull()
    })

    it("combines the workspace scope with the job search", async () => {
      serve()
      render(<ShellJobsCard workspaceSelection={{ kind: "all" }} />)
      await flush()

      fireEvent.change(screen.getByRole("searchbox", { name: "Search jobs" }), { target: { value: "wails" } })

      expect(screen.getByText("wails dev")).toBeDefined()
      expect(screen.queryByText("pnpm dev")).toBeNull()
    })

    it("never sends the workspace to the server: the list request and its sort stay as they were", async () => {
      serve()
      render(<ShellJobsCard workspaceSelection={{ kind: "workspaces", roots: [bbone] }} />)
      await flush()

      const listUrls = apiFetch.mock.calls.map(([url]) => String(url)).filter((url) => url.startsWith("/api/shell/jobs"))
      expect(listUrls).toEqual(["/api/shell/jobs"])
    })
  })

  it("error from backend is shown inline", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    render(<ShellJobsCard />)
    await selectJob()

    apiFetch.mockImplementation((url: string, options?: RequestInit) => {
      if (url === "/api/shell/jobs/a/restart" && options?.method === "POST") {
        return Promise.reject(new Error("Command blocked by user policy."))
      }
      if (url === "/api/shell/jobs" && !options?.method) return Promise.resolve(currentJobs)
      return Promise.resolve({})
    })

    await act(async () => {
      screen.getByRole("button", { name: "Restart" }).click()
    })
    await act(async () => {
      screen.getByRole("button", { name: "Confirm" }).click()
      await vi.advanceTimersByTimeAsync(0)
    })

    expect(screen.getByRole("alert").textContent).toContain("Command blocked by user policy.")
  })

  it("shows a job's auto start policy as a badge and saves a new one from the toolbar", async () => {
    currentJobs = currentJobs.map((job) => ({ ...job, restartPolicy: "UnlessStopped" }))
    render(<ShellJobsCard />)
    await selectJob()

    expect(screen.getByTitle("Auto start: Unless stopped")).toBeDefined()
    expect(screen.getByTitle("Auto start: Unless stopped").textContent).toContain("Unless stopped")
    // The dropdown has a visible caption, not only its aria-label.
    expect(screen.getByText("Restart policy")).toBeDefined()
    const trigger = screen.getByRole("combobox", { name: "Restart policy" })
    expect(trigger).toHaveProperty("disabled", false)

    fireEvent.click(trigger)
    await flush()
    const option = screen.getByRole("option", { name: "Always" })
    // Base UI ignores a bare click on an unhighlighted item: a real mouse
    // selection starts with pointerdown on the item.
    fireEvent.pointerDown(option)
    fireEvent.click(option)
    await flush()

    expect(apiFetch).toHaveBeenCalledWith(
      "/api/shell/jobs/a/policy",
      expect.objectContaining({ method: "PUT", body: JSON.stringify({ policy: "Always" }) }),
    )
    expect(screen.getByTitle("Auto start: Always")).toBeDefined()
  })

  it("keeps the policy select disabled until a job is selected, then allows a stopped job too", async () => {
    render(<ShellJobsCard />)
    await flush()
    expect(screen.getByRole("combobox", { name: "Restart policy" })).toHaveProperty("disabled", true)

    currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
    await selectJob()
    expect(screen.getByRole("combobox", { name: "Restart policy" })).toHaveProperty("disabled", false)
  })
})