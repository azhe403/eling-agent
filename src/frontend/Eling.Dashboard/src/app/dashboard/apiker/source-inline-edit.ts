import { useState } from "react"

/** A value being edited inline, tied to the id of the record it belongs to. */
export type InlineDraft = { id: string; value: string }

/**
 * The draft state every inline editor shares: open on one record, change its
 * value, close it. Keeping one hook for both the name and URL editors means
 * they cannot drift in how they hold or clear their draft.
 */
export function useInlineDraft() {
  const [draft, setDraft] = useState<InlineDraft | null>(null)

  return {
    draft,
    open: (id: string, value: string) => setDraft({ id, value }),
    change: (value: string) => setDraft((current) => (current === null ? null : { ...current, value })),
    close: () => setDraft(null),
  }
}
