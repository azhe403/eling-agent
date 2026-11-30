import { apiFetch } from "@/lib/api"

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
}

export interface ShellJobLogTail {
  jobId: string
  status: ShellJobRecord["status"]
  lines: string[]
  truncated: boolean
}

export const listJobs = () => apiFetch<ShellJobRecord[]>("/api/shell/jobs", { cache: "no-store" })

export const tailJob = (id: string, tail = 200, maxBytes = 65_536) =>
  apiFetch<ShellJobLogTail>(`/api/shell/jobs/${id}/log?tail=${tail}&maxBytes=${maxBytes}`, { cache: "no-store" })

export const stopJob = (id: string) =>
  apiFetch<ShellJobRecord>(`/api/shell/jobs/${id}/stop`, { method: "POST" })

export const forgetJob = (id: string) =>
  apiFetch<void>(`/api/shell/jobs/${id}`, { method: "DELETE" })
