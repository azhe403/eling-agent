"use client"

import { useEffect, useRef, useState, useTransition } from "react"
import { useRouter } from "next/navigation"
import { Loader2 } from "lucide-react"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { DashboardHeader } from "@/components/dashboard-header"
import { useAutoHeight } from "@/hooks/use-auto-height"
import { apiFetch } from "@/lib/api"

const TYPES = ["Fact", "Preference", "Decision", "Lesson", "Note"] as const
type MemoryType = (typeof TYPES)[number]

type Runtime = { projectRoot: string; dataDirectory: string }

// Discriminated union: scope is either the current project (no projectRoot in URL),
// an explicit project (projectRoot required), or the global scope.
type Scope =
  | { kind: "project" }
  | { kind: "scoped"; projectRoot: string }
  | { kind: "global" }

const SCOPE_PROJECT: Scope = { kind: "project" }
const SCOPE_GLOBAL: Scope = { kind: "global" }

function scopeToUrl(scope: Scope): string {
  switch (scope.kind) {
    case "project":
      return "/api/memories"
    case "global":
      return "/api/global/memories"
    case "scoped":
      return `/api/project/memories?projectRoot=${encodeURIComponent(scope.projectRoot)}`
  }
}

function scopeLabel(s: Scope): string {
  if (s.kind === "project") return "📁 Current Project"
  if (s.kind === "global") return "🌐 Global Scope"
  return `📁 ${s.projectRoot.split("\\").pop() ?? s.projectRoot.split("/").pop() ?? s.projectRoot} (Project)`
}

function scopeValue(s: Scope): string {
  if (s.kind === "project") return "project"
  if (s.kind === "global") return "global"
  return s.projectRoot
}

function parseScopeValue(value: string): Scope {
  if (value === "project") return SCOPE_PROJECT
  if (value === "global") return SCOPE_GLOBAL
  return { kind: "scoped", projectRoot: value }
}

export function CreateMemory() {
  const router = useRouter()
  const [content, setContent] = useState("")
  const [type, setType] = useState<MemoryType>("Note")
  const [tags, setTags] = useState("")
  const [scope, setScope] = useState<Scope>(SCOPE_PROJECT)
  const [runtimes, setRuntimes] = useState<Runtime[]>([])
  const [error, setError] = useState<string | null>(null)
  const [isPending, startTransition] = useTransition()
  const textareaRef = useRef<HTMLTextAreaElement | null>(null)

  useAutoHeight(textareaRef, [content])

  useEffect(() => {
    async function loadRuntimes() {
      try {
        const data = await apiFetch<Runtime[] | undefined>("/api/coordinator/runtimes", { cache: "no-store" })
        if (Array.isArray(data)) {
          setRuntimes(data)
          // Default to the first available project runtime if no explicit choice yet.
          const first = data[0]
          if (first) {
            setScope((prev) =>
              prev.kind === "project" ? { kind: "scoped", projectRoot: first.projectRoot } : prev,
            )
          }
        }
      } catch {
        // ignore — leave the default scope
      }
    }
    loadRuntimes()
  }, [])

  function submit(e: React.FormEvent) {
    e.preventDefault()
    if (!content.trim()) {
      setError("Content is required.")
      return
    }

    setError(null)
    const payload = {
      content: content.trim(),
      type,
      tags: tags
        .split(",")
        .map((t) => t.trim())
        .filter(Boolean),
    }
    const url = scopeToUrl(scope)

    startTransition(async () => {
      try {
        await apiFetch<unknown>(url, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(payload),
        })
        router.push("/dashboard/memories/")
        // Note: no setState after router.push — the component unmounts on navigation.
      } catch (e) {
        setError(e instanceof Error ? e.message : "Failed to save memory")
      }
    })
  }

  const isSubmitting = isPending || !content.trim()

  return (
    <>
      <DashboardHeader label="Create Memory" />

      <div className="mx-auto flex w-full max-w-2xl flex-1 flex-col gap-4 p-4 pt-0">
        <form onSubmit={submit} className="flex flex-col gap-4">
          <div className="flex flex-col gap-2">
            <label htmlFor="content" className="text-sm font-medium">
              Content <span className="text-destructive">*</span>
            </label>
            <textarea
              ref={textareaRef}
              id="content"
              value={content}
              onChange={(e) => setContent(e.target.value)}
              placeholder="What should Eling remember?"
              className="rounded-lg border border-input bg-transparent px-3 py-2 text-sm placeholder:text-muted-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring resize-y min-h-[80px] leading-relaxed overflow-hidden"
            />
          </div>

          <div className="grid grid-cols-1 gap-4 sm:grid-cols-3">
            <div className="flex flex-col gap-2">
              <label htmlFor="scope" className="text-sm font-medium">
                Scope
              </label>
              <Select value={scopeValue(scope)} onValueChange={(next) => setScope(parseScopeValue(next ?? "project"))}>
                <SelectTrigger id="scope" className="h-9 w-full cursor-pointer" aria-label="Scope">
                  <SelectValue>{() => scopeLabel(scope)}</SelectValue>
                </SelectTrigger>
                <SelectContent>
                  {runtimes.map((r) => (
                    <SelectItem key={r.projectRoot} value={r.projectRoot} className="cursor-pointer">
                      {scopeLabel({ kind: "scoped", projectRoot: r.projectRoot })}
                    </SelectItem>
                  ))}
                  {runtimes.length === 0 && (
                    <SelectItem value="project" className="cursor-pointer">{scopeLabel(SCOPE_PROJECT)}</SelectItem>
                  )}
                  <SelectItem value="global" className="cursor-pointer">{scopeLabel(SCOPE_GLOBAL)}</SelectItem>
                </SelectContent>
              </Select>
            </div>

            <div className="flex flex-col gap-2">
              <label htmlFor="type" className="text-sm font-medium">
                Type
              </label>
              <Select value={type} onValueChange={(next) => setType((next ?? TYPES[0]) as MemoryType)}>
                <SelectTrigger id="type" className="h-9 w-full cursor-pointer" aria-label="Type">
                  <SelectValue>{() => type}</SelectValue>
                </SelectTrigger>
                <SelectContent>
                  {TYPES.map((t) => (
                    <SelectItem key={t} value={t} className="cursor-pointer">
                      {t}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>

            <div className="flex flex-col gap-2">
              <label htmlFor="tags" className="text-sm font-medium">
                Tags{" "}
                <span className="font-normal text-muted-foreground">
                  (comma separated)
                </span>
              </label>
              <Input
                id="tags"
                value={tags}
                onChange={(e) => setTags(e.target.value)}
                placeholder="postgresql, setup"
              />
            </div>
          </div>

          {error && (
            <div className="rounded-lg border border-destructive/50 bg-destructive/10 p-3 text-sm text-destructive">
              {error}
            </div>
          )}

          <div className="flex items-center gap-2 pt-2">
            <Button type="submit" disabled={Boolean(isSubmitting)}>
              {isPending && <Loader2 className="size-4 animate-spin" />}
              Save Memory
            </Button>
            <Button
              type="button"
              variant="ghost"
              onClick={() => router.push("/dashboard/memories/")}
            >
              Cancel
            </Button>
          </div>
        </form>
      </div>
    </>
  )
}
