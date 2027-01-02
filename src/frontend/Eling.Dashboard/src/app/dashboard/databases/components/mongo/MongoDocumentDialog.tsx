import { useState } from "react"

import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { Textarea } from "@/components/ui/textarea"

export interface MongoDocumentDialogProps {
  title: string
  description: string
  /** The text the editor opens with. */
  initial: string
  /** Sends the text. A rejection keeps the dialog open, with the text as typed. */
  onSave: (text: string) => Promise<void>
  onClose: () => void
}

/** The editor of one document, for a new one and for a stored one. */
export const MongoDocumentDialog = ({ title, description, initial, onSave, onClose }: MongoDocumentDialogProps) => {
  const [text, setText] = useState(initial)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const save = async () => {
    setSaving(true)
    setError(null)
    try {
      await onSave(text)
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : String(e))
      setSaving(false)
    }
  }

  return (
    <Dialog open onOpenChange={(open) => { if (!open && !saving) onClose() }}>
      <DialogContent className="sm:max-w-3xl">
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
        </DialogHeader>
        <Textarea
          aria-label="Document"
          spellCheck={false}
          className="max-h-[60vh] min-h-64 overflow-auto font-mono text-xs"
          value={text}
          onChange={(e) => setText(e.target.value)}
        />
        {error ? <p role="alert" className="text-sm text-destructive">{error}</p> : null}
        <DialogFooter>
          <Button variant="outline" onClick={onClose} disabled={saving}>
            Cancel
          </Button>
          <Button onClick={() => { void save() }} disabled={saving || text.trim() === ""}>
            {saving ? "Saving…" : "Save"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
