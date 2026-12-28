"use client"

import { useCallback, useEffect, useState } from "react"
import { Loader2 } from "lucide-react"

import { Button } from "@/components/ui/button"
import { ApiError } from "@/lib/api"
import { readClaudeInstall, startClaudeInstall } from "./providers-api"
import type { ClaudeInstall } from "./providers-model"

const OFFICIAL_COMMANDS = [
  { label: "Linux or macOS", command: "curl -fsSL https://claude.ai/install.sh | bash" },
  { label: "Windows (PowerShell)", command: "irm https://claude.ai/install.ps1 | iex" },
]

const POLL_MS = 2000

const describeError = (error: unknown): string => (error instanceof Error ? error.message : "Request failed.")

/** Installs Claude Code on the machine the backend runs on, and follows it while it runs. */
export function ClaudeInstallPanel({ onFinished }: { onFinished: () => void }) {
  const [install, setInstall] = useState<ClaudeInstall | null>(null)
  const [unsupported, setUnsupported] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [starting, setStarting] = useState(false)
  const [showOutput, setShowOutput] = useState(false)

  const running = install?.state === "running"

  const read = useCallback(async (): Promise<ClaudeInstall | null> => {
    try {
      const current = await readClaudeInstall()
      setInstall(current)
      return current
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) setUnsupported(true)
      else setError(describeError(err))
      return null
    }
  }, [])

  useEffect(() => {
    const timer = setTimeout(() => void read(), 0)
    return () => clearTimeout(timer)
  }, [read])

  // Only while an installation runs; the other states need no polling.
  useEffect(() => {
    if (!running) return
    const timer = setInterval(() => {
      void read().then((current) => {
        if (current && current.state !== "running") onFinished()
      })
    }, POLL_MS)
    return () => clearInterval(timer)
  }, [running, read, onFinished])

  const start = async () => {
    setStarting(true)
    setError(null)
    try {
      setInstall(await startClaudeInstall())
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) setUnsupported(true)
      else setError(describeError(err))
    } finally {
      setStarting(false)
    }
  }

  if (unsupported) {
    return (
      <div className="flex flex-col gap-2 rounded-lg border p-3 text-sm">
        <p className="text-muted-foreground">
          Eling on this instance is too old to install it. Run the command for that machine there, then check again.
        </p>
        {OFFICIAL_COMMANDS.map((item) => (
          <div key={item.label} className="flex flex-col gap-1">
            <span className="text-xs font-medium text-muted-foreground">{item.label}</span>
            <code className="break-all rounded bg-muted px-2 py-1 font-mono text-xs">{item.command}</code>
          </div>
        ))}
      </div>
    )
  }

  const failed = install?.state === "failed"
  const output = install?.output ?? ""

  return (
    <div className="flex flex-col gap-2 rounded-lg border p-3 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <Button size="sm" onClick={() => void start()} disabled={running || starting}>
          {running || starting ? <Loader2 className="animate-spin" /> : null}
          {failed ? "Try again" : "Install Claude Code"}
        </Button>
        <span className="text-xs text-muted-foreground">
          {running ? (install?.message ?? "Installing Claude Code…") : `Installs Claude Code on this instance's machine`}
        </span>
      </div>
      {error ? <p className="text-xs text-destructive">{error}</p> : null}
      {!running && install?.message && install.state !== "idle" ? (
        <p className={failed ? "text-xs text-destructive" : "text-xs text-muted-foreground"}>{install.message}</p>
      ) : null}
      {output.length > 0 ? (
        <div className="flex flex-col gap-1">
          <Button size="xs" variant="ghost" className="w-fit" onClick={() => setShowOutput((shown) => !shown)}>
            {showOutput ? "Hide details" : "Show details"}
          </Button>
          {showOutput ? (
            <pre className="max-h-48 overflow-auto rounded bg-muted p-2 font-mono text-[11px] whitespace-pre-wrap">{output}</pre>
          ) : null}
        </div>
      ) : null}
    </div>
  )
}
