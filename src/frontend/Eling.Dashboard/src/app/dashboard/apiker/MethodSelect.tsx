"use client"

import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"

import { METHODS, methodColor } from "./MethodLabel"

type Props = {
  value: string
  onChange: (method: string) => void
  disabled?: boolean
}

/** The request method as a coloured dropdown; the colour matches the tree labels. */
export function MethodSelect({ value, onChange, disabled = false }: Props) {
  return (
    <Select value={value} onValueChange={(next) => onChange(next ?? "GET")} disabled={disabled}>
      <SelectTrigger
        className={`h-6 w-24 shrink-0 cursor-pointer border-0 bg-transparent px-1 text-[0.65rem] font-semibold shadow-none ${methodColor(value)}`}
        aria-label="Method"
      >
        <SelectValue>{() => value}</SelectValue>
      </SelectTrigger>
      <SelectContent>
        {METHODS.map((method) => (
          <SelectItem key={method} value={method} className={`cursor-pointer font-semibold ${methodColor(method)}`}>
            {method}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}
