"use client"

import { Autocomplete as AutocompletePrimitive } from "@base-ui/react/autocomplete"
import { X } from "lucide-react"

import { Input } from "@/components/ui/input"
import { cn } from "cn"

type AutocompleteProps = {
  value: string
  onValueChange: (value: string) => void
  /** An item was picked with the mouse or the keyboard. */
  onPick?: (value: string) => void
  /** Enter was pressed while no item was highlighted. */
  onEnter?: () => void
  onBlur?: () => void
  /** The popup is opening: the moment to load the items. */
  onOpen?: () => void
  items: readonly string[]
  /** Offer every item instead of only those matching the text. */
  showAll?: boolean
  /** Shown when no item matches the typed text. */
  emptyText: string
  placeholder?: string
  className?: string
  "aria-label": string
}

/**
 * A text field that suggests known values and filters them while typing. Any
 * text stays valid: the list is a shortcut, never a constraint.
 */
export function Autocomplete({
  value,
  onValueChange,
  onPick,
  onEnter,
  onBlur,
  onOpen,
  items,
  showAll = false,
  emptyText,
  placeholder,
  className,
  "aria-label": ariaLabel,
}: AutocompleteProps) {
  return (
    <AutocompletePrimitive.Root
      items={items}
      filter={showAll ? null : undefined}
      value={value}
      onValueChange={(next, details) => {
        onValueChange(next)
        if (details.reason === "item-press") onPick?.(next)
      }}
      onOpenChange={(open) => {
        if (open) onOpen?.()
      }}
      openOnInputClick
    >
      <div className={cn("relative", className)}>
        <AutocompletePrimitive.Input
          render={<Input />}
          aria-label={ariaLabel}
          placeholder={placeholder}
          className="pr-8"
          onBlur={onBlur}
          onKeyDown={(event) => {
            // Enter that ends an IME composition only confirms the typed characters.
            if (event.key !== "Enter" || event.nativeEvent.isComposing) return
            // A highlighted item handles Enter itself and reports it as a pick.
            if (!event.currentTarget.getAttribute("aria-activedescendant")) onEnter?.()
          }}
        />
        <AutocompletePrimitive.Clear
          aria-label={`Clear ${ariaLabel}`}
          className="absolute inset-y-0 right-1 my-auto flex size-6 cursor-pointer items-center justify-center rounded-md text-muted-foreground transition-colors outline-none hover:bg-muted hover:text-foreground"
        >
          <X className="size-3.5" aria-hidden="true" />
        </AutocompletePrimitive.Clear>
      </div>
      <AutocompletePrimitive.Portal>
        <AutocompletePrimitive.Positioner align="start" sideOffset={4} className="isolate z-50">
          <AutocompletePrimitive.Popup
            data-slot="autocomplete-content"
            className={cn(
              "max-h-64 w-max max-w-(--available-width) min-w-(--anchor-width) overflow-y-auto rounded-lg bg-popover p-1 text-sm text-popover-foreground shadow-md ring-1 ring-foreground/10 outline-hidden"
            )}
          >
            <AutocompletePrimitive.Empty>
              <p className="px-2 py-1.5 text-xs text-muted-foreground">{emptyText}</p>
            </AutocompletePrimitive.Empty>
            <AutocompletePrimitive.List>
              {(item: string) => (
                <AutocompletePrimitive.Item
                  key={item}
                  value={item}
                  className="cursor-pointer rounded-md px-2 py-1.5 outline-none select-none data-highlighted:bg-accent data-highlighted:text-accent-foreground"
                >
                  {item}
                </AutocompletePrimitive.Item>
              )}
            </AutocompletePrimitive.List>
          </AutocompletePrimitive.Popup>
        </AutocompletePrimitive.Positioner>
      </AutocompletePrimitive.Portal>
    </AutocompletePrimitive.Root>
  )
}
