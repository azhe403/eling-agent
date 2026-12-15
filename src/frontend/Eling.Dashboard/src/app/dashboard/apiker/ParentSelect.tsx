"use client"

import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

// Module ids are generated with a "mod-" prefix, so this cannot collide.
const ROOT = "root"

export type ParentOption = { id: string; name: string; depth: number }

type Props = {
  id: string
  options: ParentOption[]
  /** Null places the module at the root. */
  value: string | null
  onChange: (value: string | null) => void
  /** What the null choice is called; "Root" for a module parent. */
  rootLabel?: string
}

export function ParentSelect({ id, options, value, onChange, rootLabel = "Root" }: Props) {
  const label = options.find((o) => o.id === value)?.name ?? rootLabel

  return (
    <Select value={value ?? ROOT} onValueChange={(next) => onChange(!next || next === ROOT ? null : next)}>
      <SelectTrigger id={id} className="w-full cursor-pointer">
        <SelectValue>{() => label}</SelectValue>
      </SelectTrigger>
      <SelectContent alignItemWithTrigger={false}>
        <SelectItem value={ROOT} className="cursor-pointer">{rootLabel}</SelectItem>
        {options.map((option) => (
          <SelectItem key={option.id} value={option.id} className="cursor-pointer">
            <span style={{ paddingLeft: option.depth * 12 }}>{option.name}</span>
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}
