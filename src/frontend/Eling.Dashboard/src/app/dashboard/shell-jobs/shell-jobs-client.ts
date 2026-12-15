import { apiFetch } from "@/lib/api"

export type ShellJobRestartPolicy = "Off" | "Always" | "UnlessStopped" | "OnFailure"

export interface ShellJobRecord {
  id: string
  command: string
  workingDirectory: string
  pid: number
  processStartTicks: number
  status: "Running" | "Exited" | "Stopped" | "Lost"
  startedAt: string
  finishedAt: string | null
  exitCode: number | null
  logPath: string
  exitCodePath: string
  stopReason: string | null
  tag: string | null
  restartPolicy: ShellJobRestartPolicy
}

export interface ShellJobLogTail {
  jobId: string
  status: ShellJobRecord["status"]
  lines: string[]
  truncated: boolean
  nextOffset: number
}

/** The server arranges the rows (docs/sorting-standard.md); `query` is the sort query string. */
export const listJobs = (query = "") => apiFetch<ShellJobRecord[]>(`/api/shell/jobs${query}`, { cache: "no-store" })

export const tailJob = (id: string, tail = 200, maxBytes = 65_536) =>
  apiFetch<ShellJobLogTail>(`/api/shell/jobs/${id}/log?tail=${tail}&maxBytes=${maxBytes}`, { cache: "no-store" })

export const stopJob = (id: string) =>
  apiFetch<ShellJobRecord>(`/api/shell/jobs/${id}/stop`, { method: "POST" })

/** Rerun an existing job's stored command and working directory; no arbitrary command is created. */
export const restartJob = (id: string) =>
  apiFetch<ShellJobRecord>(`/api/shell/jobs/${id}/restart`, { method: "POST" })

/** Start a known non-running job; same safe rerun-existing-job action as restart. */
export const startJob = restartJob

export const forgetJob = (id: string) =>
  apiFetch<void>(`/api/shell/jobs/${id}`, { method: "DELETE" })

/** The supervisor starts and restarts this job on its own, following the policy. */
export const setJobPolicy = (id: string, policy: ShellJobRestartPolicy) =>
  apiFetch<ShellJobRecord>(`/api/shell/jobs/${id}/policy`, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ policy }),
  })

/** The live log: server-sent events that start with the current tail. */
export const jobStreamUrl = (id: string, tail = 200) => `/api/shell/jobs/${id}/stream?tail=${tail}`
