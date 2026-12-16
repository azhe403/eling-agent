"use client"

import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

import { findEnvironment, type EffectiveEnvironment } from "./environments"

// Not a legal environment choice: it stands for "follow the module's default".
const FOLLOW_DEFAULT = "\u0000default"

type Props = {
  options: EffectiveEnvironment[]
  fallback: EffectiveEnvironment | null
  /** The chosen name; empty follows the default. */
  chosen: string
  onChoose: (name: string) => void
}

export function EnvironmentSelect({ options, fallback, chosen, onChoose }: Props) {
  // A name this module does not have shows as the default, which is what runs.
  const match = chosen ? findEnvironment(options, chosen) : undefined
  const defaultLabel = fallback ? `Default (${fallback.environment.name})` : "No default"
  const active = match?.environment ?? fallback?.environment
  // The indicator follows whatever a run would actually use, like the server's guard does.
  const guarded = active?.blocksMutations === true
  const label = options.length === 0 ? "No environment" : `${guarded ? "🛡 " : ""}${match?.environment.name ?? defaultLabel}`

  return (
    <Select
      value={match?.environment.name ?? FOLLOW_DEFAULT}
      onValueChange={(value) => onChoose(!value || value === FOLLOW_DEFAULT ? "" : value)}
      disabled={options.length === 0}
    >
      <SelectTrigger className="max-w-56 min-w-40 cursor-pointer max-sm:max-w-40" aria-label="Environment for runs"
        title={guarded ? "Mutation guard: only GET, HEAD and OPTIONS requests can be sent" : undefined}>
        <SelectValue>{() => label}</SelectValue>
      </SelectTrigger>
      <SelectContent align="end" alignItemWithTrigger={false} className="w-72">
        <SelectItem value={FOLLOW_DEFAULT} className="cursor-pointer">{defaultLabel}</SelectItem>
        {options.map(({ environment }) => (
          <SelectItem key={environment.id} value={environment.name} className="cursor-pointer">
            <span className="flex min-w-0 flex-col">
              <span>{environment.blocksMutations ? "🛡 " : ""}{environment.name}</span>
              <span className="truncate text-xs text-muted-foreground">{environment.baseUrl}</span>
            </span>
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}
