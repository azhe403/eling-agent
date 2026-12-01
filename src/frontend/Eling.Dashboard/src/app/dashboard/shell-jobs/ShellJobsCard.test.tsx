import { act, fireEvent, render, screen } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { ShellJobsCard } from "./ShellJobsCard"

const apiFetch = vi.hoisted(() => vi.fn())

vi.mock("@/lib/api", () => ({
  apiFetch,
  ApiError: class ApiError extends Error {},
}))

vi.mock("@/components/dashboard-header", () => ({
  DashboardHeader: ({ label }: { label: string }) => <div>{label}</div>,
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
  },
]

let currentJobs: typeof jobs

function mockApi() {
  currentJobs = jobs.map((job) => ({ ...job }))
  apiFetch.mockImplementation((url: string, options?: RequestInit) => {
    if (url === "/api/shell/jobs" && !options?.method) {
      return Promise.resolve(currentJobs)
    }
    if (url.startsWith("/api/shell/jobs/a/log")) {
      const status = currentJobs[0]?.status ?? "Running"
      return Promise.resolve({ jobId: "a", status, lines: ["line 1", "line 2"], truncated: false })
    }
    if (url === "/api/shell/jobs/a/stop") {
      currentJobs = currentJobs.map((job) => ({ ...job, status: "Stopped" }))
      return Promise.resolve({ ...jobs[0], status: "Stopped" })
    }
    if (url === "/api/shell/jobs/a" && options?.method === "DELETE") {
      return Promise.resolve({ ok: true })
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
    mockApi()
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it("shows a running job with its pid, polls its log while selected, and stops polling when paused", async () => {
    render(<ShellJobsCard />)
    await selectJob()

    expect(screen.getByText("PID 4242")).toBeDefined()
    expect(screen.getByText("Running")).toBeDefined()

    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_000)
    })
    const tailCalls = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log"))
    expect(tailCalls.length).toBeGreaterThanOrEqual(2)

    await act(async () => {
      screen.getByRole("switch", { name: "Pause" }).click()
      await vi.advanceTimersByTimeAsync(3_000)
    })
    const afterPause = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log")).length
    await act(async () => {
      await vi.advanceTimersByTimeAsync(3_000)
    })
    const afterWait = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log")).length
    expect(afterWait).toBe(afterPause)
  })

  it("stops polling once the selected job finishes", async () => {
    render(<ShellJobsCard />)
    await selectJob()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1_100)
    })
    const before = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log")).length

    currentJobs = currentJobs.map((job) => ({ ...job, status: "Exited" }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1_100)
    })
    const afterFinish = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log")).length

    await act(async () => {
      await vi.advanceTimersByTimeAsync(3_000)
    })
    const afterWait = apiFetch.mock.calls.filter(([url]) => String(url).startsWith("/api/shell/jobs/a/log")).length
    expect(before).toBeGreaterThan(0)
    expect(afterWait).toBe(afterFinish)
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
    expect(log.scrollTop).toBe(500)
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
    const tailCalls = () => apiFetch.mock.calls.filter(([url]) => String(url).includes("/log")).length
    const before = tailCalls()
    await nextListPoll()
    expect(tailCalls()).toBe(before)
  })

  it("keeps refreshing the list while log polling is paused, and recovers after a failed poll", async () => {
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

  it("renders an inline error for an unknown job instead of a toast", async () => {
    apiFetch.mockImplementation((url: string, options?: RequestInit) => {
      if (url === "/api/shell/jobs" && !options?.method) {
        return Promise.resolve([{ ...jobs[0], id: "missing", command: "missing job" }])
      }
      if (String(url).startsWith("/api/shell/jobs/missing/log")) {
        return Promise.reject(new Error("Unknown job missing."))
      }
      return Promise.resolve({})
    })

    render(<ShellJobsCard />)
    await selectJob("missing job")
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1_100)
    })

    expect(screen.getByRole("alert").textContent).toContain("Unknown job missing.")
  })
})
