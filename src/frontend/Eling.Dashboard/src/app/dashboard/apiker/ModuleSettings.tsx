"use client"

import { useCallback, useEffect, useState } from "react"

import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"

import type { ApikerEnvironment, ApikerModule, ApikerNode, ApikerSpecSource } from "./apiker-client"
import type { EffectiveEnvironment } from "./environments"
import { ModuleEnvironments } from "./ModuleEnvironments"
import type { InheritedGroup } from "./header-text"
import { ModuleGeneral } from "./ModuleGeneral"
import { ModuleHeaders } from "./ModuleHeaders"
import { ModuleSource } from "./ModuleSource"
import { MODULE_SECTIONS, type ModuleSection } from "./tabs-state"

const SECTION_LABELS: Record<ModuleSection, string> = {
  general: "General",
  headers: "Headers",
  source: "OpenAPI source",
  environments: "Environments",
}

type Props = {
  /** The section this tab showed last time, if it was saved. */
  initialSection?: ModuleSection
  onSectionChange: (section: ModuleSection) => void
  module: ApikerModule
  tree: ApikerNode[]
  childCount: number
  endpointCount: number
  /** The module's sources, highest priority first. */
  specs: ApikerSpecSource[]
  inherited: InheritedGroup[]
  environments: ApikerEnvironment[]
  effective: EffectiveEnvironment | null
  inheritedFrom: string | null
  onChanged: () => Promise<void>
  onDelete: () => Promise<void>
  /** True while any section holds unsaved edits. */
  onDirtyChange: (moduleId: string, dirty: boolean) => void
}

/** A module's settings tab. Every section stays mounted, so switching keeps unsaved edits. */
export function ModuleSettings({
  module, tree, childCount, endpointCount, specs, inherited, environments, effective, inheritedFrom,
  onChanged, onDelete, onDirtyChange, initialSection, onSectionChange,
}: Props) {
  // A module that groups other modules does not take a spec of its own. One that
  // already has a source keeps the section, or it could no longer be managed.
  const hasSource = childCount === 0 || specs.length > 0
  const [chosen, setSection] = useState<ModuleSection>(
    () => initialSection ?? (specs.some((s) => s.lastError) ? "source" : "general"))
  const section = chosen === "source" && !hasSource ? "general" : chosen
  const [dirty, setDirty] = useState<Partial<Record<ModuleSection, boolean>>>({})

  // Returning the same object when nothing changed keeps the sections' effects from looping.
  const mark = useCallback((key: ModuleSection, value: boolean) =>
    setDirty((prev) => (Boolean(prev[key]) === value ? prev : { ...prev, [key]: value })), [])
  const markGeneral = useCallback((value: boolean) => mark("general", value), [mark])
  const markHeaders = useCallback((value: boolean) => mark("headers", value), [mark])
  const markSource = useCallback((value: boolean) => mark("source", value), [mark])
  const markEnvironments = useCallback((value: boolean) => mark("environments", value), [mark])

  // A hidden section is unmounted, so whatever was typed in it no longer counts.
  const anyDirty = Boolean(dirty.general || dirty.environments || (hasSource && dirty.source) || dirty.headers)
  useEffect(() => onDirtyChange(module.id, anyDirty), [module.id, anyDirty, onDirtyChange])

  return (
    <Card className="@container">
      <CardContent className="flex flex-col gap-4 @2xl:flex-row">
        <nav
          aria-label={`${module.name} settings`}
          className="flex shrink-0 flex-wrap gap-1 border-b pb-3 @2xl:w-40 @2xl:flex-col @2xl:flex-nowrap @2xl:border-r @2xl:border-b-0 @2xl:pr-3 @2xl:pb-0"
        >
          {MODULE_SECTIONS.filter((id) => id !== "source" || hasSource).map((id) => (
            <Button
              key={id}
              variant={section === id ? "secondary" : "ghost"}
              className="cursor-pointer justify-start gap-2 font-normal"
              aria-current={section === id ? "page" : undefined}
              onClick={() => { setSection(id); onSectionChange(id) }}
            >
              {SECTION_LABELS[id]}
              {id === "source" && specs.some((s) => s.lastError) && (
                <>
                  <span className="size-2 rounded-full bg-destructive" aria-hidden="true" />
                  <span className="sr-only">(last import failed)</span>
                </>
              )}
              {dirty[id] && <span className="text-xs text-muted-foreground">edited</span>}
            </Button>
          ))}
        </nav>

        <div className="min-w-0 flex-1">
          <div hidden={section !== "general"}>
            <ModuleGeneral
              key={module.updatedAt}
              module={module}
              tree={tree}
              childCount={childCount}
              endpointCount={endpointCount}
              onChanged={onChanged}
              onDelete={onDelete}
              onDirtyChange={markGeneral}
            />
          </div>
          <div hidden={section !== "headers"}>
            <ModuleHeaders
              key={module.updatedAt}
              module={module}
              inherited={inherited}
              environmentName={effective?.environment.name ?? null}
              environmentNames={[...new Set([
                ...environments.map((environment) => environment.name),
                ...(effective ? [effective.environment.name] : []),
              ])]}
              onChanged={onChanged}
              onDirtyChange={markHeaders}
            />
          </div>
          {hasSource && (
            <div hidden={section !== "source"}>
              <ModuleSource
                key={`${module.id}:${specs.map((s) => s.id).join(",")}`}
                moduleId={module.id}
                moduleName={module.name}
                specs={specs}
                onChanged={onChanged}
                onDirtyChange={markSource}
              />
            </div>
          )}
          <div hidden={section !== "environments"}>
            <ModuleEnvironments
              moduleId={module.id}
              environments={environments}
              effective={effective}
              inheritedFrom={inheritedFrom}
              onChanged={onChanged}
              onDirtyChange={markEnvironments}
            />
          </div>
        </div>
      </CardContent>
    </Card>
  )
}
