import { Fragment } from "react"

import { parsePayload } from "./approvals-client"

/** The known payload fields when the text is a JSON object, the raw text otherwise. */
export function PayloadDetails({ payload }: { payload: string }) {
  const fields = parsePayload(payload)
  const rows: Array<[string, string]> = []
  const sql = fields && typeof fields.sql === "string" && fields.sql.length > 0 ? fields.sql : null
  if (fields) {
    if (typeof fields.key === "string" && fields.key.length > 0) rows.push(["Key", fields.key])
    if (typeof fields.database === "number" || (typeof fields.database === "string" && fields.database.length > 0)) {
      rows.push(["Database", String(fields.database)])
    }
    if (typeof fields.ttlSeconds === "number") rows.push(["TTL", `${fields.ttlSeconds}s`])
    if (typeof fields.persist === "boolean") rows.push(["Persist", fields.persist ? "yes" : "no"])
    if (typeof fields.valuePreview === "string" && fields.valuePreview.length > 0) {
      rows.push(["Value", fields.valuePreview])
    }
    if (typeof fields.verb === "string" && fields.verb.length > 0) rows.push(["Verb", fields.verb])
    if (typeof fields.maxAffectedRows === "number") rows.push(["Row limit", String(fields.maxAffectedRows)])
    if (typeof fields.identity === "string" && fields.identity.length > 0) {
      rows.push(["Identity", fields.identity])
    }
    if (typeof fields.vhost === "string" && fields.vhost.length > 0) rows.push(["Vhost", fields.vhost])
    if (typeof fields.target === "string" && fields.target.length > 0) rows.push(["Target", fields.target])
    if (typeof fields.count === "number") rows.push(["Count", String(fields.count)])

  }

  if (rows.length === 0 && !sql) {
    return (
      <pre className="max-h-40 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
        {payload}
      </pre>
    )
  }

  return (
    <div className="flex flex-col gap-2">
      {sql ? (
        <pre className="max-h-52 overflow-auto rounded-md bg-muted/50 p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">
          {sql}
        </pre>
      ) : null}
      {rows.length > 0 ? (
        <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-xs">
          {rows.map(([label, value]) => (
            <Fragment key={label}>
              <dt className="uppercase tracking-wide text-muted-foreground">{label}</dt>
              <dd className="min-w-0 font-mono break-all text-foreground">{value}</dd>
            </Fragment>
          ))}
        </dl>
      ) : null}
    </div>
  )
}
