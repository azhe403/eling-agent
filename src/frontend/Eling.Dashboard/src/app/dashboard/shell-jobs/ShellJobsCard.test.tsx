import { act, render, screen } from "@testing-library/react"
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

    expect(screen.getByText("4242")).toBeDefined()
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
