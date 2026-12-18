"use client"

import { NameDialog } from "./NameDialog"

type Props = {
  mode: "duplicate" | "rename"
  /** The preset being copied or renamed. */
  sourceName: string
  /** The name the field starts with, selected so it can be typed over. */
  initialName: string
  /** Names already used by the presets of the same request, the source excluded. */
  takenNames: string[]
  busy: boolean
  /** The server's refusal, shown inside the dialog. */
  failure: string | null
  onCancel: () => void
  onConfirm: (name: string) => void
}

/**
 * The default name for a copy: "<name> (copy)", then the next free
 * "(copy N)" - the same rule the server applies to a blank name, so the
 * pre-filled field never starts out invalid.
 */
export function copyNameFor(sourceName: string, takenNames: string[]): string {
  const used = new Set(takenNames.map((name) => name.toLowerCase()))
  let candidate = `${sourceName} (copy)`
  let suffix = 2
  while (used.has(candidate.toLowerCase())) {
    candidate = `${sourceName} (copy ${suffix++})`
  }
  return candidate
}

/**
 * The preset name dialog: duplicate and rename both ask here, on the shared
 * name dialog with the preset's own wording and taken-name check.
 */
export function PresetNameDialog({
  mode,
  sourceName,
  initialName,
  takenNames,
  busy,
  failure,
  onCancel,
  onConfirm,
}: Props) {
  return (
    <NameDialog
      inputId="apiker-preset-name"
      title={mode === "duplicate" ? "Duplicate preset" : "Rename preset"}
      description={mode === "duplicate"
        ? `A copy of ${sourceName} with the same saved inputs.`
        : "The preset keeps its saved inputs; only its name changes."}
      initialName={initialName}
      takenNames={takenNames}
      takenMessage="A preset with that name already exists"
      busy={busy}
      failure={failure}
      confirmLabel={mode === "duplicate" ? "Duplicate" : "Rename"}
      busyLabel="Saving"
      onCancel={onCancel}
      onConfirm={onConfirm}
    />
  )
}
