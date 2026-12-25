"use client"

import { useState } from "react"

import { Autocomplete } from "@/components/ui/autocomplete"

type AuditFilterFieldProps = {
  label: string
  placeholder: string
  className?: string
  /** The filter the list is showing now. */
  value: string
  onApply: (value: string) => void
  options: readonly string[]
  onOpen: () => void
}

/**
 * One name filter of the audit trail. The API matches a name exactly, so a half
 * typed one would empty the list: the text applies on a pick, Enter or leaving
 * the field, and clearing it applies at once.
 */
export function AuditFilterField({
  label,
  placeholder,
  className,
  value,
  onApply,
  options,
  onOpen,
}: AuditFilterFieldProps) {
  const [draft, setDraft] = useState(value)
  const [shownValue, setShownValue] = useState(value)

  // The applied filter lives in the URL, so it can change without this field.
  if (value !== shownValue) {
    setShownValue(value)
    setDraft(value)
  }

  const apply = (next: string) => {
    if (next.trim() !== value.trim()) onApply(next.trim())
  }

  return (
    <Autocomplete
      aria-label={label}
      placeholder={placeholder}
      className={className}
      value={draft}
      onValueChange={(next) => {
        setDraft(next)
        if (next === "") apply(next)
      }}
      onPick={apply}
      onEnter={() => apply(draft)}
      onBlur={() => apply(draft)}
      onOpen={onOpen}
      items={options}
      // Untouched text is the current filter, not a search: offer the other names.
      showAll={draft === value}
      emptyText="No matching name in this time range."
    />
  )
}
