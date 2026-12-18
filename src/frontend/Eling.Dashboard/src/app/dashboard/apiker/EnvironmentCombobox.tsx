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
 * A free-text environment name with the known names offered underneath. The
 * field stays an ordinary text input - a name that is not in the list is still
 * valid - the popover only suggests, filtered as you type. It replaces the
 * native datalist, whose popup cannot be styled, filtered or tested.
 */
export function EnvironmentCombobox({ id, value, onChange, options, placeholder, onEnter, onEscape, ariaLabel = "Environment name", autoFocus = false }: Props) {
  const [open, setOpen] = useState(false)
  const needle = value.trim().toLowerCase()
  const matching = needle.length === 0
    ? options
    : options.filter((name) => name.toLowerCase().includes(needle))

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
          onChange={(e) => {
            onChange(e.target.value)
            setOpen(true)
          }}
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
        {matching.length === 0 ? (
          <p className="px-2 py-1.5 text-xs text-muted-foreground">
            No environment matches &quot;{value.trim()}&quot; - the typed name is still used.
          </p>
        ) : (
          <ul role="listbox" aria-label="Environment names" className="flex max-h-56 flex-col overflow-y-auto">
            {matching.map((name) => (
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
        )}
      </PopoverContent>
    </Popover>
  )
}
