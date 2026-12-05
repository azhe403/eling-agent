"use client"

import { Copy, LoaderCircle, Play } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"


import type { ApikerEnvironment, ApikerStep } from "./apiker-client"
import { CodeEditor } from "./CodeEditor"
import { requestUrl } from "./environments"
import { MethodName } from "./MethodLabel"
import { isQueryOn, missingPathParams, parseTemplate, previewUrl, type RequestInputs } from "./request-inputs"

const METHODS_WITH_BODY = new Set(["POST", "PUT", "PATCH", "DELETE"])

export function showsBody(step: ApikerStep) {
  return METHODS_WITH_BODY.has(step.method) || Boolean(step.body)
}

function Field({ id, label, value, onChange, required }: {
  id: string
  label: string
  value: string
  onChange: (value: string) => void
  required?: boolean
}) {
  return (
    <div className="grid gap-1">
      <Label htmlFor={id} className="font-mono text-xs font-normal text-muted-foreground">
        {label}{required && <span className="text-destructive" aria-hidden="true">*</span>}
      </Label>
      <Input id={id} value={value} required={required} onChange={(e) => onChange(e.target.value)} />
    </div>
  )
}

/**
 * A parsed query parameter with a switch of its own: the value stays typed and
 * only its place in the request is toggled, so a parameter can be tried
 * without and then put back without retyping it.
 */
function QueryField({ id, label, value, on, onChange, onToggle }: {
  id: string
  label: string
  value: string
  on: boolean
  onChange: (value: string) => void
  onToggle: (on: boolean) => void
}) {
  return (
    <div className="grid gap-1">
      <div className="flex items-center justify-between gap-2">
        <Label htmlFor={id} className="font-mono text-xs font-normal text-muted-foreground">
          {label}
        </Label>
        <label className="flex cursor-pointer items-center gap-1.5 text-xs text-muted-foreground select-none">
          <Checkbox
            checked={on}
            onCheckedChange={(checked) => onToggle(Boolean(checked))}
            aria-label={`Send ${label}`}
          />
          Send
        </label>
      </div>
      <Input
        id={id}
        value={value}
        disabled={!on}
        onChange={(e) => onChange(e.target.value)}
        className={on ? undefined : "opacity-60"}
      />
    </div>
  )
}

type Props = {
  /** Where the request lives and what it is called. */
  caption: string
  step: ApikerStep
  /** The environment a run would use. */
  environment: ApikerEnvironment | undefined
  inputs: RequestInputs
  sending: boolean
  onChange: (inputs: RequestInputs) => void
  onSend: () => void
  /** Duplicate the stored request; absent when it cannot be. */
  onDuplicate?: () => void
}

/** One endpoint: its URL as it will be sent, and everything that can be filled in. */
export function RequestPanel({ caption, step, environment, inputs, sending, onChange, onSend, onDuplicate }: Props) {
  const { pathParams, queryParams } = parseTemplate(step.pathOrUrl)
  const url = requestUrl(previewUrl(step.pathOrUrl, inputs), environment)
  const missing = missingPathParams(step.pathOrUrl, inputs)

  return (
    <Card>
      <CardContent>
        <form className="flex flex-col gap-4" noValidate onSubmit={(e) => { e.preventDefault(); onSend() }}>
          <div className="flex flex-col gap-2">
            <p className="text-xs text-muted-foreground wrap-anywhere">{caption}</p>
            <div className="flex flex-wrap items-center gap-2">
              <div className="flex min-w-0 flex-1 basis-64 items-baseline gap-2 rounded-lg border bg-muted/30 px-3 py-1.5">
                <MethodName method={step.method} />
                <p className="min-w-0 font-mono text-xs wrap-anywhere">{url ?? previewUrl(step.pathOrUrl, inputs)}</p>
              </div>
              {onDuplicate !== undefined && (
                <Button type="button" variant="outline" className="cursor-pointer gap-1.5" onClick={onDuplicate} title="Save a copy as a separate request">
                  <Copy aria-hidden="true" /> Duplicate
                </Button>
              )}
              <Button
                type="submit"
                className="cursor-pointer"
                disabled={sending || url === null || missing.length > 0}
              >
                {sending
                  ? <LoaderCircle className="motion-safe:animate-spin" aria-hidden="true" />
                  : <Play aria-hidden="true" />}
                {sending ? "Sending" : "Send"}
              </Button>
            </div>
            {url === null ? (
              <p className="text-sm text-destructive">
                No base URL for this request. Open the module&apos;s settings in the sidebar, then Environments.
              </p>
            ) : missing.length > 0 && (
              <p className="text-xs text-muted-foreground">Fill {missing.join(", ")} to send.</p>
            )}
          </div>

          {pathParams.length > 0 && (
            <fieldset className="grid gap-2 sm:grid-cols-2">
              <legend className="mb-2 text-sm font-medium">Path parameters</legend>
              {pathParams.map((name) => (
                <Field
                  key={name}
                  id={`apiker-path-${name}`}
                  label={name}
                  required
                  value={inputs.path[name] ?? ""}
                  onChange={(value) => onChange({ ...inputs, path: { ...inputs.path, [name]: value } })}
                />
              ))}
            </fieldset>
          )}

          {/* An endpoint the spec gives no query parameters has nothing to offer here;
              a value already saved on the tab keeps the field so it is not lost silently. */}
          {(queryParams.length > 0 || inputs.extra.trim() !== "") && (
          <fieldset className="grid gap-2 sm:grid-cols-2">
            <legend className="mb-2 text-sm font-medium">Query parameters</legend>
            {queryParams.map(({ label, key }) => (
              <QueryField
                key={key}
                id={`apiker-query-${key}`}
                label={label}
                value={inputs.query[key] ?? ""}
                on={isQueryOn(inputs, key)}
                onChange={(value) => onChange({ ...inputs, query: { ...inputs.query, [key]: value } })}
                onToggle={(on) => onChange({
                  ...inputs,
                  queryOff: on
                    ? Object.fromEntries(Object.entries(inputs.queryOff).filter(([name]) => name !== key))
                    : { ...inputs.queryOff, [key]: true },
                })}
              />
            ))}
            <Input
              aria-label="Additional query parameters"
              className="font-mono sm:col-span-2 md:text-xs"
              placeholder="Additional, as a=1&b=2"
              value={inputs.extra}
              onChange={(e) => onChange({ ...inputs, extra: e.target.value })}
            />
          </fieldset>
          )}

          {showsBody(step) && (
            <div className="grid gap-2">
              <Label>Body</Label>
              <CodeEditor
                label="Request body"
                height={240}
                value={inputs.body}
                onChange={(body) => onChange({ ...inputs, body })}
                onSubmit={() => { if (!sending && url !== null && missing.length === 0) onSend() }}
              />
              <p className="text-xs text-muted-foreground">Ctrl+Enter sends.</p>
            </div>
          )}

          <p className="text-xs text-muted-foreground">These values are saved on the server with this tab.</p>
        </form>
      </CardContent>
    </Card>
  )
}
