import { Fragment, useMemo, useState } from "react"

import { Button } from "@/components/ui/button"
import { copyText } from "@/lib/clipboard"
import {
  MONGO_MAX_COLUMNS,
  mongoCell,
  mongoColumns,
  type MongoLayout,
} from "@/app/dashboard/databases/components/mongo/mongo-table"

/** One document as pretty JSON, the form the bordered block shows and copy takes. */
export const formatDocument = (doc: unknown): string => JSON.stringify(doc, null, 2)

const LAYOUTS: { id: MongoLayout; label: string }[] = [
  { id: "table", label: "Table" },
  { id: "json", label: "JSON" },
]

export const MongoLayoutToggle = ({ layout, onChange }: { layout: MongoLayout; onChange: (next: MongoLayout) => void }) => (
  <div role="group" aria-label="Layout" className="flex gap-1">
    {LAYOUTS.map((l) => (
      <Button
        key={l.id}
        size="sm"
        variant={layout === l.id ? "secondary" : "ghost"}
        aria-pressed={layout === l.id}
        onClick={() => onChange(l.id)}
      >
        {l.label}
      </Button>
    ))}
  </div>
)

/** What a reader may do to one stored document. Left out where the documents are not the stored ones. */
export type MongoDocumentActions = {
  onEdit: (id: unknown) => void
  onDelete: (id: unknown) => void
}

const DocumentJson = ({ doc, actions }: { doc: unknown; actions?: MongoDocumentActions }) => {
  const [copied, setCopied] = useState(false)
  // Without an _id, as when a projection drops it, there is no way to name the stored document.
  const named = typeof doc === "object" && doc !== null && "_id" in doc ? doc : null
  return (
    <div className="rounded-md border bg-muted/30">
      <div className="flex items-center justify-end border-b px-2 py-0.5">
        {actions && named ? (
          <>
            <Button size="sm" variant="ghost" onClick={() => actions.onEdit(named._id)}>
              Edit
            </Button>
            <Button size="sm" variant="ghost" className="text-destructive" onClick={() => actions.onDelete(named._id)}>
              Delete
            </Button>
          </>
        ) : null}
        <Button size="sm" variant="ghost" onClick={() => { void copyText(formatDocument(doc)).then(setCopied) }}>
          {copied ? "Copied" : "Copy"}
        </Button>
      </div>
      <pre className="overflow-x-auto p-2 font-mono text-xs leading-relaxed">{formatDocument(doc)}</pre>
    </div>
  )
}

const DocumentTable = ({ documents, actions }: { documents: readonly unknown[]; actions?: MongoDocumentActions }) => {
  const [openRow, setOpenRow] = useState<number | null>(null)
  const columns = useMemo(() => mongoColumns(documents), [documents])
  const shown = columns.slice(0, MONGO_MAX_COLUMNS)

  return (
    <>
      {columns.length > shown.length ? (
        <p className="pb-1 text-xs text-muted-foreground">
          Showing {shown.length} of {columns.length} fields. Open a row, or use a projection, to see the others.
        </p>
      ) : null}
      <table className="min-w-full border-collapse text-xs">
        <thead className="sticky top-0 z-10 bg-muted">
          <tr>
            <th className="w-8 border-b px-1 py-1">
              <span className="sr-only">Open</span>
            </th>
            {shown.map((c) => (
              <th key={c} className="whitespace-nowrap border-b px-2 py-1 text-left font-mono font-medium">
                {c}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {documents.map((doc, i) => (
            <Fragment key={i}>
              <tr className="cursor-pointer border-b hover:bg-muted/40" onClick={() => setOpenRow(openRow === i ? null : i)}>
                <td className="px-1 text-center">
                  <button
                    type="button"
                    aria-label={`Document ${i + 1} as JSON`}
                    aria-expanded={openRow === i}
                    className="px-1 text-muted-foreground"
                  >
                    {openRow === i ? "▾" : "▸"}
                  </button>
                </td>
                {shown.map((c) => {
                  const cell = mongoCell(doc, c)
                  return (
                    <td
                      key={c}
                      title={cell.text || undefined}
                      className={`max-w-80 truncate px-2 py-1 font-mono ${cell.kind === "value" ? "" : "text-muted-foreground"} ${cell.kind === "null" ? "italic" : ""}`}
                    >
                      {cell.text}
                    </td>
                  )
                })}
              </tr>
              {openRow === i ? (
                <tr className="border-b">
                  <td colSpan={shown.length + 1} className="p-2">
                    <DocumentJson doc={doc} actions={actions} />
                  </td>
                </tr>
              ) : null}
            </Fragment>
          ))}
        </tbody>
      </table>
    </>
  )
}

/** The documents of one page or pipeline run, as a table whose rows open to JSON, or as JSON blocks. */
export const MongoDocuments = ({ documents, layout, actions }: {
  documents: readonly unknown[]
  layout: MongoLayout
  actions?: MongoDocumentActions
}) => (
  <div className="min-h-0 flex-1 space-y-2 overflow-auto">
    {documents.length === 0 ? null : layout === "table" ? (
      <DocumentTable documents={documents} actions={actions} />
    ) : (
      documents.map((doc, i) => <DocumentJson key={i} doc={doc} actions={actions} />)
    )}
  </div>
)
