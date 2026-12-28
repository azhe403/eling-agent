"use client"

import { useCallback, useEffect, useState } from "react"

import { useBackendRecovery } from "@/hooks/use-backend-recovery"
import { ApiError, apiFetch } from "@/lib/api"

export interface UpdateInstallResult {
  status: string
  currentVersion: string
  installedVersion: string
  latestVersion: string | null
  updateAvailable: boolean
  restartRequired: boolean
  releaseUrl: string | null
  assetName: string | null
  installDirectory: string
  appliedAt: string | null
  message: string
  nextStep: string | null
}

export interface UpdateInstallState {
  phase: string
  percent: number
  message: string | null
  running: boolean
  result: UpdateInstallResult | null
  updatedAt: string
}

export interface UpdateLastRecord {
  fromVersion: string
  toVersion: string
  installedVersion: string
  appliedAt: string
  status: string
}

export interface UpdateStatusView {
  currentVersion: string
  latestVersion: string | null
  updateAvailable: boolean
  releaseUrl: string | null
  releaseNotes: string | null
  checkedAt: string
  channel: string
  installedVersion: string | null
  restartRequired: boolean
  installSupported: boolean
  lastUpdate: UpdateLastRecord | null
  install: UpdateInstallState | null
}

const PHASE_LABEL: Record<string, string> = {
  checking: "Checking the release…",
  downloading: "Downloading…",
  verifying: "Verifying the download…",
  staging: "Unpacking…",
  applying: "Installing…",
}

/**
 * Update state for the dashboard banner and the Settings Updates panel. The install
 * runs in the backend; this hook only starts and polls it.
 */
export function useUpdateStatus({ pollIntervalMs = 1000 }: { pollIntervalMs?: number } = {}) {
  const [status, setStatus] = useState<UpdateStatusView | null>(null)
  const [install, setInstall] = useState<UpdateInstallState | null>(null)
  const [checking, setChecking] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const absorb = useCallback((next: UpdateStatusView) => {
    setStatus(next)
    setInstall(next.install ?? null)
  }, [])

  const load = useCallback(async () => {
    try {
      absorb(await apiFetch<UpdateStatusView>("/api/update/status"))
      setError(null)
    } catch (e) {
      setError(e instanceof Error ? e.message : "Failed to load the update status.")
    }
  }, [absorb])

  useEffect(() => {
    const timer = setTimeout(() => {
      void load()
    }, 0)
    return () => clearTimeout(timer)
  }, [load])

  useBackendRecovery(() => void load())

  // Poll only while an install runs; the backend owns the work, this is just
  // the window into it.
  useEffect(() => {
    if (!install?.running) return
    const timer = setTimeout(async () => {
      try {
        const next = await apiFetch<UpdateInstallState>("/api/update/install-status")
        setInstall(next)
        if (!next.running) void load()
      } catch (e) {
        setError(e instanceof Error ? e.message : "Lost track of the install.")
      }
    }, pollIntervalMs)
    return () => clearTimeout(timer)
  }, [install, pollIntervalMs, load])

  const checkNow = useCallback(async () => {
    setChecking(true)
    setError(null)
    try {
      absorb(await apiFetch<UpdateStatusView>("/api/update/check", { method: "POST" }))
    } catch (e) {
      setError(e instanceof Error ? e.message : "The update check failed.")
    } finally {
      setChecking(false)
    }
  }, [absorb])

  const startInstall = useCallback(async () => {
    setError(null)
    try {
      const started = await apiFetch<UpdateInstallState>("/api/update/install", { method: "POST" })
      setInstall(started)
    } catch (e) {
      // 409 means another run already owns the slot: attach to it instead of
      // reporting a failure.
      if (e instanceof ApiError && e.status === 409) {
        setInstall((current) =>
          current ?? {
            phase: "checking",
            percent: 0,
            message: "An update is already running.",
            running: true,
            result: null,
            updatedAt: new Date().toISOString(),
          }
        )
        return
      }

      setError(e instanceof Error ? e.message : "The install could not be started.")
    }
  }, [])

  return { status, install, checking, error, load, checkNow, startInstall }
}

export type UpdateStatusState = ReturnType<typeof useUpdateStatus>

/** Values both update surfaces derive from the same status and install state. */
export function describeUpdate(status: UpdateStatusView | null, install: UpdateInstallState | null) {
  const updateAvailable = status?.updateAvailable === true
  const restartRequired = status?.restartRequired === true
  const running = install?.running === true
  const failed = install?.phase === "failed" || install?.result?.status === "failed"
  const finished = install?.result != null && !running

  return {
    updateAvailable,
    restartRequired,
    running,
    failed,
    finished,
    installed: status?.installedVersion ?? status?.currentVersion ?? "unknown",
    latest: status?.latestVersion ?? install?.result?.latestVersion ?? "unknown",
    percent: Math.max(0, Math.min(100, install?.percent ?? 0)),
    phaseLabel:
      install?.message ??
      (install ? PHASE_LABEL[install.phase] : null) ??
      (running ? "Installing…" : null),
    canInstall: updateAvailable && !running && status?.installSupported !== false,
    canCheck: !running,
  }
}
