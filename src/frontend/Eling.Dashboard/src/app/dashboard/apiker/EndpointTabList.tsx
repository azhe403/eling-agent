"use client"

import { useEffect, useRef, type MouseEvent } from "react"
import { LoaderCircle, Settings2, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { TabsList, TabsTrigger } from "@/components/ui/tabs"
import { cn } from "@/lib/utils"

import { MethodLabel } from "./MethodLabel"
import { isModuleTab } from "./module-tabs"

type Props = {
  tabs: Array<{ id: string; name: string; method?: string }>
  activeId: string
  /** Tabs with a run in flight; they show a spinner. */
  runningIds: ReadonlySet<string>
  onClose: (id: string) => void
  /** A right-click on a tab row, with the row it happened on. */
  onContextMenu?: (event: MouseEvent, id: string) => void
}

/** One scrolling row of open endpoints and module settings. Must be rendered inside Tabs. */
export function EndpointTabList({ tabs, activeId, runningIds, onClose, onContextMenu }: Props) {
  const list = useRef<HTMLDivElement>(null)

  // The scrollbar is hidden, so a plain mouse wheel moves the strip sideways.
  // Attached by hand because React's wheel handler cannot stop the page scroll.
  useEffect(() => {
    const strip = list.current
    if (!strip) return
    const onWheel = (event: WheelEvent) => {
      if (strip.scrollWidth <= strip.clientWidth || Math.abs(event.deltaX) > Math.abs(event.deltaY)) return
      event.preventDefault()
      strip.scrollLeft += event.deltaY
    }
    strip.addEventListener("wheel", onWheel, { passive: false })
    return () => strip.removeEventListener("wheel", onWheel)
  }, [])

  // Opening from the sidebar may activate a tab that is scrolled out of sight.
  // Only the strip is scrolled, never the page.
  useEffect(() => {
    const strip = list.current
    const item = strip?.querySelector<HTMLElement>("[data-current=true]")
    if (!strip || !item) return
    const box = strip.getBoundingClientRect()
    const target = item.getBoundingClientRect()
    if (target.left < box.left) strip.scrollLeft -= box.left - target.left
    else if (target.right > box.right) strip.scrollLeft += target.right - box.right
  }, [activeId, tabs.length])

  return (
    <TabsList
      ref={list}
      variant="line"
      aria-label="Open endpoints"
      className="sticky top-0 z-30 w-full justify-start gap-0 overflow-x-auto overflow-y-hidden border-b bg-background p-0 [scrollbar-width:none] group-data-[orientation=horizontal]/tabs:h-10"
    >
      {tabs.map((tab) => {
        const active = tab.id === activeId
        return (
          <div
            key={tab.id}
            data-current={active}
            onContextMenu={onContextMenu === undefined ? undefined : (event) => onContextMenu(event, tab.id)}
            className={cn(
              "flex h-full shrink-0 items-center gap-0.5 border-b-2 pr-1",
              active ? "border-foreground bg-muted/50" : "border-transparent hover:bg-muted/30",
            )}
          >
            <TabsTrigger
              value={tab.id}
              className="h-full max-w-72 flex-none cursor-pointer rounded-none px-2.5 text-xs font-normal after:hidden"
              title={tab.name}
              aria-label={isModuleTab(tab.id) ? `${tab.name} settings` : `${tab.method ? `${tab.method} ` : ""}${tab.name}`}
            >
              {isModuleTab(tab.id) ? (
                <span className="flex min-w-0 items-center gap-1.5">
                  <Settings2 className="size-3.5" aria-hidden="true" />
                  <span className="truncate">{tab.name}</span>
                </span>
              ) : (
                <span className="flex min-w-0 items-center gap-1.5">
                  <MethodLabel method={tab.method} name={tab.name} />
                  {runningIds.has(tab.id) && (
                    <LoaderCircle className="size-3 shrink-0 motion-safe:animate-spin" aria-hidden="true" />
                  )}
                </span>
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
        )
      })}
    </TabsList>
  )
}
