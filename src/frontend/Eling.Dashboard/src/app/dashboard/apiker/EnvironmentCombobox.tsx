"use client"

import { useState } from "react"
import { ChevronDown } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover"

type Props = {
  id: string
  value: string
  onChange: (value: string) => void
  /** Known environment names, offered but never enforced. */
  options: readonly string[]
  placeholder?: string
  /** Enter in the field, for the caller's own submit (e.g. adding the entry). */
  onEnter?: () => void
  /** Escape in the field, after the suggestion popover closes. */
  onEscape?: () => void
  /** The field's accessible name; "Environment name" unless a caller needs its own. */
  ariaLabel?: string
  /** Focus the field when it appears, e.g. when an inline editor opens. */
  autoFocus?: boolean
}

/**
 * A free-text environment name; typing never opens the list. The chevron opens
 * every known name to pick from, and a name that is not in the list is still valid.
 */
export function EnvironmentCombobox({ id, value, onChange, options, placeholder, onEnter, onEscape, ariaLabel = "Environment name", autoFocus = false }: Props) {
  const [open, setOpen] = useState(false)

  return (
    <Popover open={open} onOpenChange={setOpen}>
      <div className="flex min-w-0 flex-1 basis-40 items-center gap-1">
        <Input
          id={id}
          autoFocus={autoFocus}
          value={value}
          placeholder={placeholder}
          aria-label={ariaLabel}
          className="h-8 min-w-0 flex-1"
          onChange={(e) => onChange(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault()
              setOpen(false)
              onEnter?.()
            }
            if (e.key === "Escape") {
              setOpen(false)
              if (onEscape) {
                e.preventDefault()
                onEscape()
              }
            }
          }}
        />
        <PopoverTrigger
          render={<Button type="button" variant="ghost" size="icon-sm" />}
          className="size-7 shrink-0 cursor-pointer text-muted-foreground"
          aria-label="Environment suggestions"
          title="Environment suggestions"
          disabled={options.length === 0}
        >
          <ChevronDown className="size-3" aria-hidden="true" />
        </PopoverTrigger>
      </div>
      <PopoverContent align="start" className="w-64 p-1">
        <ul role="listbox" aria-label="Environment names" className="flex max-h-56 flex-col overflow-y-auto">
          {options.map((name) => (
            <li key={name}>
              <button
                type="button"
                role="option"
                aria-selected={name === value}
                className="w-full cursor-pointer rounded-md px-2 py-1.5 text-left text-xs hover:bg-muted aria-selected:bg-muted"
                onClick={() => {
                  onChange(name)
                  setOpen(false)
                }}
              >
                {name}
              </button>
            </li>
          ))}
        </ul>
      </PopoverContent>
    </Popover>
  )
}
