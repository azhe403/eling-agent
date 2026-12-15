"use client"

import { useEffect, useRef } from "react"
import { LoaderCircle, Terminal, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { cn } from "@/lib/utils"

import type { OpenTab } from "./tabs-state"

const PILL = "h-full flex-none cursor-pointer rounded-none text-[11px] font-normal after:hidden"
// The parent strip's active tab: a 2px foreground line over the strip's border.
const ACTIVE = "border-b-2 border-foreground bg-muted/50 text-foreground"
const INACTIVE = "border-b-2 border-transparent text-muted-foreground hover:bg-muted/30"

type Props = {
  /** The open preset sub tabs of the parent tab. */
  subTabs: OpenTab[]
  /** The active child id, or null while the parent's own inputs are shown. */
  activeId: string | null
  /** Tabs with a run in flight; they show a spinner. */
  runningIds: ReadonlySet<string>
  /** Whether the parent request itself is running. */
  requestRunning: boolean
  /** The last sent request as curl; when set, a read-only Curl tab is offered. */
  curl?: string
  /** Whether the Curl tab is the one shown. */
  curlActive?: boolean
  onSelectCurl?: () => void
  onSelect: (childId: string | null) => void
  onClose: (childId: string) => void
}

/**
 * Second-level tabs inside a request tab: the request itself, then one entry
 * per open preset. Presets are snapshots, so a sub tab is just another view of
 * the same request with its own inputs.
 */
export function PresetTabRow({ subTabs, activeId, runningIds, requestRunning, curl, curlActive, onSelectCurl, onSelect, onClose }: Props) {
  const list = useRef<HTMLDivElement>(null)

  // Opening a preset from the tree may activate a pill scrolled out of sight.
  // Only the strip scrolls, never the page.
  useEffect(() => {
    const strip = list.current
    const item = strip?.querySelector<HTMLElement>("[data-current=true]")
    if (!strip || !item) return
    const box = strip.getBoundingClientRect()
    const target = item.getBoundingClientRect()
    if (target.left < box.left) strip.scrollLeft -= box.left - target.left
    else if (target.right > box.right) strip.scrollLeft += target.right - box.right
  }, [activeId, subTabs.length])

  if (subTabs.length === 0 && curl === undefined) return null

  return (
    <Tabs
      value={curlActive ? "curl" : (activeId ?? "main")}
      onValueChange={(value) => {
        if (value === "curl") { onSelectCurl?.(); return }
        onSelect(value === "main" ? null : String(value))
      }}
    >
      <TabsList
        ref={list}
        variant="line"
        aria-label="Preset tabs"
        className="sticky top-10 z-20 h-8 w-full justify-start gap-0 overflow-x-auto overflow-y-hidden rounded-none border-b bg-muted p-0 [scrollbar-width:none]"
      >
        <div
          data-current={activeId === null}
          className={cn("flex h-full shrink-0 items-center", activeId === null ? ACTIVE : INACTIVE)}
        >
          <TabsTrigger value="main" className={cn(PILL, "gap-1.5 px-2.5")}>
            Request
            {requestRunning && (
              <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
            )}
          </TabsTrigger>
        </div>
        {subTabs.map((tab) => (
          <div
            key={tab.id}
            data-current={tab.id === activeId}
            className={cn("flex h-full shrink-0 items-center gap-0.5 pr-1", tab.id === activeId ? ACTIVE : INACTIVE)}
          >
            <TabsTrigger
              value={tab.id}
              title={tab.name}
              className={cn(PILL, "min-w-16 max-w-56 gap-1.5 px-2")}
            >
              <span className="truncate">{tab.name}</span>
              {runningIds.has(tab.id) && (
                <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
              )}
            </TabsTrigger>
            <Button
              variant="ghost"
              size="icon-xs"
              className="cursor-pointer text-muted-foreground"
              aria-label={`Close ${tab.name}`}
              onClick={() => onClose(tab.id)}
            >
              <X aria-hidden="true" />
            </Button>
          </div>
        ))}
        {curl !== undefined && (
          <div
            data-current={curlActive === true}
            className={cn("flex h-full shrink-0 items-center", curlActive ? ACTIVE : INACTIVE)}
          >
            <TabsTrigger value="curl" className={cn(PILL, "gap-1.5 px-2.5")}>
              <Terminal className="size-3" aria-hidden="true" />
              Curl
            </TabsTrigger>
          </div>
        )}
      </TabsList>
    </Tabs>
  )
}
