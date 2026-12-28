"use client"

import { useMemo, useState } from "react"

import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { SegmentedControl } from "@/components/ui/segmented-control"
import { Switch } from "@/components/ui/switch"
import {
  modelNames,
  parseTokens,
  sizeOf,
  sizeText,
  type Message,
  type ProviderProfile,
} from "./providers-model"

type Filter = "all" | "shown" | "hidden"
type Sort = "name" | "size"

interface ProviderModelsProps {
  profile: ProviderProfile
  /** The model in the form, which is what Save and Test use. */
  chosen: string
  busy: boolean
  message: Message | null
  onLoad: () => void
  onChoose: (model: string) => void
  onHiddenChange: (hidden: string[]) => void
  onSizesChange: (sizes: Record<string, number>) => void
}

/** The models of one stored provider: load them, pick one, hide some, and enter sizes for an API provider. */
export function ProviderModels({
  profile,
  chosen,
  busy,
  message,
  onLoad,
  onChoose,
  onHiddenChange,
  onSizesChange,
}: ProviderModelsProps) {
  const [search, setSearch] = useState("")
  const [filter, setFilter] = useState<Filter>("all")
  const [sort, setSort] = useState<Sort>("name")
  const [sizeDrafts, setSizeDrafts] = useState<Record<string, string>>({})
  const [sizeErrors, setSizeErrors] = useState<Record<string, string>>({})

  const isApi = profile.kind === "api"
  const hidden = useMemo(() => new Set(profile.hiddenModels ?? []), [profile.hiddenModels])
  const names = useMemo(() => modelNames(profile), [profile])
  const term = search.trim()

  const visible = useMemo(() => {
    const matching = names.filter((name) => {
      const label = profile.modelLabels?.[name] ?? ""
      const text = term.toLowerCase()
      if (text && !name.toLowerCase().includes(text) && !label.toLowerCase().includes(text)) return false
      if (filter === "shown") return !hidden.has(name)
      if (filter === "hidden") return hidden.has(name)
      return true
    })
    if (sort === "size") {
      // An unknown size is not the smallest one, so it goes last.
      return [...matching].sort((a, b) => {
        const sizeA = sizeOf(profile, a)?.tokens
        const sizeB = sizeOf(profile, b)?.tokens
        if (sizeA === undefined && sizeB === undefined) return a.localeCompare(b)
        if (sizeA === undefined) return 1
        if (sizeB === undefined) return -1
        return sizeB - sizeA
      })
    }
    return matching
  }, [names, term, filter, sort, hidden, profile])

  const typedIsNew = term.length > 0 && !names.includes(term)

  const toggleHidden = (name: string) => {
    const next = hidden.has(name) ? [...hidden].filter((item) => item !== name) : [...hidden, name]
    onHiddenChange(next.sort((a, b) => a.localeCompare(b)))
  }

  const commitSize = (name: string) => {
    const text = sizeDrafts[name] ?? ""
    const entered = { ...(profile.manualContextSizes ?? {}) }
    if (text.trim() === "") {
      delete entered[name]
    } else {
      const tokens = parseTokens(text)
      if (tokens === null) {
        setSizeErrors((errors) => ({ ...errors, [name]: "Write it like 200k, 1M or 131072." }))
        return
      }
      entered[name] = tokens
    }
    setSizeErrors((errors) => {
      const next = { ...errors }
      delete next[name]
      return next
    })
    onSizesChange(entered)
  }

  const chosenText = chosen ? chosen : profile.kind === "claude-code" ? "Default model" : "None chosen yet"

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <span className="text-xs font-medium text-muted-foreground">Model</span>
        <span className="min-w-0 truncate text-sm">{chosenText}</span>
        <Button size="xs" variant="ghost" disabled={busy || chosen === ""} onClick={() => onChoose("")}>
          {profile.kind === "claude-code" ? "Use the default" : "Clear"}
        </Button>
        <Button size="xs" variant="outline" className="ml-auto" disabled={busy} onClick={onLoad}>
          Load models
        </Button>
      </div>

      {message ? (
        <p className={message.type === "error" ? "text-xs text-destructive" : "text-xs text-muted-foreground"}>
          {message.text}
        </p>
      ) : null}

      {names.length > 0 ? (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <Input
              value={search}
              onChange={(event) => setSearch(event.target.value)}
              placeholder="Search models"
              aria-label="Search models"
              className="h-8 max-w-56"
              spellCheck={false}
              autoComplete="off"
            />
            <SegmentedControl<Filter>
              label="Show models"
              options={["all", "shown", "hidden"]}
              value={filter}
              onChange={setFilter}
              getLabel={(option) => (option === "all" ? "All" : option === "shown" ? "Shown" : "Hidden")}
            />
            <SegmentedControl<Sort>
              label="Sort models"
              options={["name", "size"]}
              value={sort}
              onChange={setSort}
              getLabel={(option) => (option === "name" ? "Name" : "Size")}
            />
          </div>

          {typedIsNew ? (
            <Button size="sm" variant="outline" className="w-fit" disabled={busy} onClick={() => onChoose(term)}>
              Use “{term}” as typed
            </Button>
          ) : null}

          {visible.length === 0 ? (
            <p className="text-xs text-muted-foreground">No model matches the search.</p>
          ) : (
            <ul className="flex max-h-96 flex-col divide-y overflow-y-auto rounded-lg border">
              {visible.map((name) => {
                const size = sizeOf(profile, name)
                const isChosen = name === chosen
                const isHidden = hidden.has(name)
                const label = profile.modelLabels?.[name]
                return (
                  <li key={name} className="flex flex-wrap items-center gap-2 px-3 py-2">
                    <div className="flex min-w-0 flex-1 flex-col">
                      <span className="truncate font-mono text-xs">{name}</span>
                      {label ? <span className="truncate text-[11px] text-muted-foreground">{label}</span> : null}
                    </div>
                    {sizeText(size, profile.kind) ? (
                      <Badge variant="outline" className="text-[10px]">
                        {sizeText(size, profile.kind)}
                      </Badge>
                    ) : null}
                    {isApi ? (
                      <div className="flex flex-col">
                        <Input
                          aria-label={`Context size of ${name}`}
                          aria-invalid={sizeErrors[name] ? true : undefined}
                          placeholder="Size, e.g. 200k"
                          value={sizeDrafts[name] ?? (profile.manualContextSizes?.[name] !== undefined ? String(profile.manualContextSizes[name]) : "")}
                          onChange={(event) => setSizeDrafts((drafts) => ({ ...drafts, [name]: event.target.value }))}
                          onBlur={() => commitSize(name)}
                          onKeyDown={(event) => {
                            if (event.key === "Enter") commitSize(name)
                          }}
                          disabled={busy}
                          className="h-7 w-32 text-xs"
                          autoComplete="off"
                        />
                        {sizeErrors[name] ? <span className="text-[11px] text-destructive">{sizeErrors[name]}</span> : null}
                      </div>
                    ) : null}
                    <Button
                      size="xs"
                      variant={isChosen ? "secondary" : "outline"}
                      aria-pressed={isChosen}
                      disabled={busy || isChosen}
                      onClick={() => onChoose(name)}
                    >
                      {isChosen ? "Chosen" : "Use"}
                    </Button>
                    <label className="flex items-center gap-1.5 text-xs text-muted-foreground">
                      <Switch
                        size="sm"
                        checked={!isHidden}
                        disabled={busy}
                        onCheckedChange={() => toggleHidden(name)}
                        aria-label={`Offer ${name} in chats`}
                      />
                      {isHidden ? "Hidden" : "Shown"}
                    </label>
                  </li>
                )
              })}
            </ul>
          )}
        </>
      ) : (
        <p className="text-xs text-muted-foreground">
          No models yet. Load them, or type a model name in the form above.
        </p>
      )}
    </div>
  )
}
