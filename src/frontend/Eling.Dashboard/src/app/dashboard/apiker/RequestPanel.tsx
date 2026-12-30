"use client"

import { useState } from "react"
import { Braces, Copy, LoaderCircle, Play, Plus, Trash2, X } from "lucide-react"

import { Button } from "@/components/ui/button"
import { Card, CardContent } from "@/components/ui/card"
import { Checkbox } from "@/components/ui/checkbox"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select"
import { Switch } from "@/components/ui/switch"
import { usePersistedState } from "@/lib/persisted-state"


import type { ApikerBodyType, ApikerEnvironment, ApikerPathParam, ApikerQueryInPath, ApikerStep } from "./apiker-client"
import { CodeEditor } from "./CodeEditor"
import { requestUrl } from "./environments"
import { MethodBadge } from "./MethodLabel"
import { MethodSelect } from "./MethodSelect"
import { extraQueryKeys, isQueryOn, missingPathParams, parameterType, parseTemplate, patchFormField, previewUrl, removeFormField, removeQueryParam, renameQueryParam, setAllQueryOn, type QueryValueType, type RequestInputs } from "./request-inputs"
import { literalParams, removeRow, replaceRow } from "./query-in-path"
import { usePathView } from "./use-path-view"

const METHODS_WITH_BODY = new Set(["POST", "PUT", "PATCH", "DELETE"])

export function showsBody(step: ApikerStep) {
  return METHODS_WITH_BODY.has(step.method) || Boolean(step.body)
}

/** Strictly valid JSON, re-indented; null when it does not parse. */
function strictJson(text: string): string | null {
  try {
    return JSON.stringify(JSON.parse(text), null, 2)
  } catch {
    return null // Not JSON.
  }
}

const PLACEHOLDER = "__apiker_placeholder_"

/**
 * The body re-indented when it parses as JSON, tolerating unquoted
 * {{variables}} (a template like {"amount":{{amount}}} is not strict JSON):
 * each one is swapped for a quoted sentinel, the document is formatted, and
 * the sentinels are turned back into the original placeholders. Null when the
 * text is not JSON even with that allowance.
 */
function prettyJson(text: string): string | null {
  const strict = strictJson(text)
  if (strict !== null) return strict

  const placeholders: string[] = []
  const rewritten: string[] = []
  let inString = false
  for (let i = 0; i < text.length; i++) {
    const c = text[i]
    if (inString && c === "\\") {
      rewritten.push(c, text[i + 1] ?? "")
      i++
      continue
    }
    if (c === "\"") inString = !inString
    if (!inString && c === "{" && text[i + 1] === "{") {
      const end = text.indexOf("}}", i + 2)
      if (end > 0) {
        placeholders.push(text.slice(i, end + 2))
        rewritten.push(`"${PLACEHOLDER}${placeholders.length - 1}__"`)
        i = end + 1
        continue
      }
    }
    rewritten.push(c)
  }

  const formatted = strictJson(rewritten.join(""))
  if (formatted === null) return null
  return placeholders.reduce(
    (acc, original, index) => acc.replaceAll(`"${PLACEHOLDER}${index}__"`, original),
    formatted)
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
 * The query parameters as a table: one row per parameter with a send switch,
 * name, value, inferred type and description. Template parameters come from the
 * stored path and cannot be removed (only switched off); parameters added by
 * hand can be renamed and removed. Type is display-only - the value is sent as
 * typed.
 */
const PARAM_GRID = "grid grid-cols-[1.25rem_minmax(0,1fr)_minmax(0,1fr)_4.5rem_minmax(0,1fr)_1.25rem] items-center gap-2"
const TYPE_TONE: Record<QueryValueType, string> = {
  string: "text-emerald-600 dark:text-emerald-400",
  integer: "text-violet-600 dark:text-violet-400",
  boolean: "text-amber-600 dark:text-amber-400",
}

function QueryParamsTable({ template, inputs, onChange, params, editable, onParamsChange, queryInPath, onQueryInPathChange }: {
  template: string
  inputs: RequestInputs
  onChange: (inputs: RequestInputs) => void
  /** The stored path's query as the server shapes it; the literal rows come from here. */
  params: ApikerPathParam[]
  /** Literal rows can change only where the path can be saved. */
  editable: boolean
  onParamsChange: (params: ApikerPathParam[]) => void
  queryInPath: ApikerQueryInPath
  onQueryInPathChange?: (setting: ApikerQueryInPath) => void
}) {
  const { queryParams } = parseTemplate(template)
  const templateKeys = new Set(queryParams.map((param) => param.key))
  const extras = extraQueryKeys(template, inputs)
  const names = [...queryParams.map((param) => param.key), ...extras]
  const allOn = names.length > 0 && names.every((name) => isQueryOn(inputs, name))
  const [draft, setDraft] = useState<{ name: string; value: string; on: boolean } | null>(null)
  const descriptions = inputs.queryDesc ?? {}

  const toggle = (name: string, on: boolean) => onChange({
    ...inputs,
    queryOff: on
      ? Object.fromEntries(Object.entries(inputs.queryOff).filter(([key]) => key !== name))
      : { ...inputs.queryOff, [name]: true },
  })
  const setValue = (name: string, value: string) =>
    onChange({ ...inputs, query: { ...inputs.query, [name]: value } })
  const setDescription = (name: string, description: string) =>
    onChange({ ...inputs, queryDesc: { ...descriptions, [name]: description } })

  const addDraft = () => {
    if (draft === null) return
    const name = draft.name.trim()
    if (name) {
      onChange({
        ...inputs,
        query: { ...inputs.query, [name]: draft.value },
        queryOff: draft.on
          ? Object.fromEntries(Object.entries(inputs.queryOff).filter(([key]) => key !== name))
          : { ...inputs.queryOff, [name]: true },
      })
    }
    setDraft(null)
  }

  const row = (name: string, label: string, editable: boolean, key: string) => {
    const on = isQueryOn(inputs, name)
    const value = inputs.query[name] ?? ""
    return (
      <div key={key} className={`${PARAM_GRID} border-b border-border/50 pb-1`}>
        <Checkbox checked={on} onCheckedChange={(checked) => toggle(name, Boolean(checked))} aria-label={`Send ${label}`} className="border-muted-foreground/40" />
        {editable ? (
          <Input
            key={name}
            defaultValue={name}
            className="h-7 font-mono text-xs"
            aria-label={`${label} name`}
            onBlur={(e) => {
              const next = e.target.value.trim()
              if (!next || next === name || inputs.query[next] !== undefined || templateKeys.has(next)) {
                e.target.value = name
                return
              }
              onChange(renameQueryParam(inputs, name, next))
            }}
            onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); e.currentTarget.blur() } }}
          />
        ) : (
          <span className="truncate font-mono text-xs" title={label}>{label}</span>
        )}
        <Input
          value={value}
          onChange={(e) => setValue(name, e.target.value)}
          className={`h-7 font-mono text-xs ${on ? "" : "opacity-60"}`}
          aria-label={`${label} value`}
        />
        <span className={`font-mono text-xs ${TYPE_TONE[parameterType(value)]}`}>{parameterType(value)}</span>
        <Input
          value={descriptions[name] ?? ""}
          placeholder="-"
          onChange={(e) => setDescription(name, e.target.value)}
          className="h-7 text-xs"
          aria-label={`${label} description`}
        />
        {editable ? (
          <Button type="button" variant="ghost" size="icon-sm" className="size-6 cursor-pointer text-muted-foreground" title="Remove parameter" aria-label={`Remove ${label}`} onClick={() => onChange(removeQueryParam(inputs, name))}>
            <Trash2 className="size-3" aria-hidden="true" />
          </Button>
        ) : <span />}
      </div>
    )
  }

  // Literal rows are part of the path: always sent, so their checkbox is fixed on.
  const literalRow = (param: ApikerPathParam, index: number) => {
    const value = param.value ?? ""
    return (
      <div key={`l-${index}`} className={`${PARAM_GRID} border-b border-border/50 pb-1`}>
        <Checkbox checked disabled aria-label={`Send ${param.name}`} className="border-muted-foreground/40" />
        <Input
          defaultValue={param.name}
          key={`n-${param.name}`}
          disabled={!editable}
          className="h-7 font-mono text-xs"
          aria-label={`${param.name} name`}
          onBlur={(e) => {
            const next = e.target.value.trim()
            if (!next || next === param.name) { e.target.value = param.name; return }
            onParamsChange(replaceRow(params, index, { name: next }))
          }}
          onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); e.currentTarget.blur() } }}
        />
        <Input
          defaultValue={value}
          key={`v-${index}-${value}`}
          disabled={!editable}
          className="h-7 font-mono text-xs"
          aria-label={`${param.name} value`}
          onBlur={(e) => { if (e.target.value !== value) onParamsChange(replaceRow(params, index, { value: e.target.value })) }}
          onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); e.currentTarget.blur() } }}
        />
        <span className={`font-mono text-xs ${TYPE_TONE[parameterType(value)]}`}>{parameterType(value)}</span>
        <Input
          value={descriptions[param.name] ?? ""}
          placeholder="-"
          onChange={(e) => setDescription(param.name, e.target.value)}
          className="h-7 text-xs"
          aria-label={`${param.name} description`}
        />
        {editable ? (
          <Button type="button" variant="ghost" size="icon-sm" className="size-6 cursor-pointer text-muted-foreground" title="Remove parameter" aria-label={`Remove ${param.name}`} onClick={() => onParamsChange(removeRow(params, index))}>
            <Trash2 className="size-3" aria-hidden="true" />
          </Button>
        ) : <span />}
      </div>
    )
  }

  return (
    <div className="grid gap-1.5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <Label className="text-sm font-medium">Query parameters</Label>
        {onQueryInPathChange !== undefined && (
          <label className="flex cursor-pointer items-center gap-2 text-xs text-muted-foreground">
            <Switch
              checked={queryInPath === "fields"}
              onCheckedChange={(checked) => onQueryInPathChange(checked ? "fields" : "keep")}
              aria-label="Show the query in the path as rows"
            />
            Query as rows
          </label>
        )}
      </div>
      <div className={`${PARAM_GRID} min-h-8 border-b pb-1 text-xs text-muted-foreground`}>
        <Checkbox
          checked={allOn}
          disabled={names.length === 0}
          onCheckedChange={(checked) => onChange(setAllQueryOn(inputs, names, Boolean(checked)))}
          aria-label={allOn ? "Uncheck all parameters" : "Check all parameters"}
          title={allOn ? "Uncheck all" : "Check all"}
          className="border-muted-foreground/40"
        />
        <span>Name</span>
        <span>Value</span>
        <span>Type</span>
        <span>Description</span>
        <span />
      </div>
      {queryParams.map(({ label, key }) => row(key, label, false, `t-${key}`))}
      {params.flatMap((param, index) => (param.isPlaceholder ? [] : [literalRow(param, index)]))}
      {extras.map((name) => row(name, name, true, `e-${name}`))}
      {draft === null ? (
        <Button type="button" variant="ghost" size="sm" className="w-fit cursor-pointer gap-1.5 text-xs text-muted-foreground" onClick={() => setDraft({ name: "", value: "", on: true })}>
          <Plus aria-hidden="true" /> Add a new param
        </Button>
      ) : (
        <div className={`${PARAM_GRID} border-b border-border/50 pb-1`}>
          <Checkbox
            checked={draft.on}
            onCheckedChange={(checked) => setDraft({ ...draft, on: Boolean(checked) })}
            aria-label="Send new parameter"
            className="border-muted-foreground/40"
          />
          <Input
            autoFocus
            value={draft.name}
            placeholder="name"
            className="h-7 font-mono text-xs"
            aria-label="New parameter name"
            onChange={(e) => setDraft({ ...draft, name: e.target.value })}
            onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); addDraft() } if (e.key === "Escape") setDraft(null) }}
          />
          <Input
            value={draft.value}
            placeholder="value"
            className="h-7 font-mono text-xs"
            aria-label="New parameter value"
            onChange={(e) => setDraft({ ...draft, value: e.target.value })}
            onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); addDraft() } if (e.key === "Escape") setDraft(null) }}
          />
          <span className={`font-mono text-xs ${TYPE_TONE[parameterType(draft.value)]}`}>{parameterType(draft.value)}</span>
          <span />
          <Button type="button" variant="ghost" size="icon-sm" className="size-6 cursor-pointer text-muted-foreground" title="Cancel" aria-label="Cancel new parameter" onClick={() => setDraft(null)}>
            <X className="size-3" aria-hidden="true" />
          </Button>
        </div>
      )}
    </div>
  )
}

const BODY_TYPE_OPTIONS: Array<{ value: string; label: string }> = [
  { value: "auto", label: "Auto" },
  { value: "json", label: "JSON" },
  { value: "text", label: "Text" },
  { value: "urlencoded", label: "Form URL-encoded" },
  { value: "multipart", label: "Multipart form" },
]

/**
 * The rows of an urlencoded or multipart body: send switch, name, value and a
 * file switch for multipart. The rows are the body, so no text editor shows
 * beside them.
 */
function FormFieldsTable({ inputs, onChange, allowFiles }: {
  inputs: RequestInputs
  onChange: (inputs: RequestInputs) => void
  allowFiles: boolean
}) {
  const grid = allowFiles
    ? "grid grid-cols-[1.25rem_minmax(0,1fr)_minmax(0,1.5fr)_4rem_1.25rem] items-center gap-2"
    : "grid grid-cols-[1.25rem_minmax(0,1fr)_minmax(0,1.5fr)_1.25rem] items-center gap-2"

  return (
    <div className="grid gap-1.5">
      <div className={`${grid} min-h-8 border-b pb-1 text-xs text-muted-foreground`}>
        <span />
        <span>Name</span>
        <span>Value</span>
        {allowFiles && <span>File</span>}
        <span />
      </div>
      {inputs.formFields.map((field, index) => (
        <div key={index} className={`${grid} border-b border-border/50 pb-1`}>
          <Checkbox
            checked={field.enabled}
            onCheckedChange={(checked) => onChange(patchFormField(inputs, index, { enabled: Boolean(checked) }))}
            aria-label={`Send ${field.name || `field ${index + 1}`}`}
            className="border-muted-foreground/40"
          />
          <Input
            value={field.name}
            onChange={(e) => onChange(patchFormField(inputs, index, { name: e.target.value }))}
            placeholder="name"
            className="h-7 font-mono text-xs"
            aria-label={`Field ${index + 1} name`}
          />
          <Input
            value={field.value}
            onChange={(e) => onChange(patchFormField(inputs, index, { value: e.target.value }))}
            placeholder={field.isFile ? "C:/path/to/file" : "value"}
            className="h-7 font-mono text-xs"
            aria-label={`Field ${index + 1} value`}
          />
          {allowFiles && (
            <label className="flex cursor-pointer items-center gap-1 text-xs text-muted-foreground select-none">
              <Checkbox
                checked={field.isFile}
                onCheckedChange={(checked) => onChange(patchFormField(inputs, index, { isFile: Boolean(checked) }))}
                aria-label={`Field ${index + 1} is a file`}
                className="border-muted-foreground/40"
              />
              file
            </label>
          )}
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            className="size-6 cursor-pointer text-muted-foreground"
            title="Remove field"
            aria-label={`Remove field ${index + 1}`}
            onClick={() => onChange(removeFormField(inputs, index))}
          >
            <Trash2 className="size-3" aria-hidden="true" />
          </Button>
        </div>
      ))}
      <Button
        type="button"
        variant="ghost"
        size="sm"
        className="w-fit cursor-pointer gap-1.5 text-xs text-muted-foreground"
        onClick={() => onChange({ ...inputs, formFields: [...inputs.formFields, { name: "", value: "", enabled: true, isFile: false }] })}
      >
        <Plus aria-hidden="true" /> Add a field
      </Button>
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
  /** Save a new stored path; absent when the path is locked to its spec. */
  onPathSave?: (pathOrUrl: string, method: string) => void
  /** The query-in-path setting; the toggle is offered only with its change handler. */
  queryInPath?: ApikerQueryInPath
  onQueryInPathChange?: (setting: ApikerQueryInPath) => void
}

/** One endpoint: its URL as it will be sent, and everything that can be filled in. */
export function RequestPanel({ caption, step, environment, inputs, sending, onChange, onSend, onDuplicate, onPathSave, queryInPath = "keep", onQueryInPathChange }: Props) {
  const { pathParams } = parseTemplate(step.pathOrUrl)
  const url = requestUrl(previewUrl(step.pathOrUrl, inputs), environment)
  const missing = missingPathParams(step.pathOrUrl, inputs)
  const pathState = usePathView(step.pathOrUrl, queryInPath)
  const { view: pathView, storedView, draft: pathDraft, setDraft: setPathDraft } = pathState
  const [methodDraft, setMethodDraft] = useState(step.method)
  const [methodFor, setMethodFor] = useState(step.method)
  if (methodFor !== step.method) {
    setMethodFor(step.method)
    setMethodDraft(step.method)
  }
  // Dirty against the stored shape: a draft that differs from the field's stored
  // path, or an applied shape whose full text differs from the stored one.
  const storedText = storedView?.pathOrUrl ?? step.pathOrUrl
  const storedShown = storedView?.path ?? step.pathOrUrl
  const pathDirty = onPathSave !== undefined && (
    (pathDraft.trim().length > 0 && pathDraft.trim() !== storedShown)
    || (pathView?.pathOrUrl ?? storedText) !== storedText)
  const methodDirty = onPathSave !== undefined && methodDraft !== step.method
  const dirty = pathDirty || methodDirty
  // Save stores the full text, query included, never just the field's path.
  const savePath = () => {
    if (!dirty) return
    const save = (pathOrUrl: string) => {
      const text = pathOrUrl.trim()
      if (text.length > 0 && (text !== step.pathOrUrl || methodDraft !== step.method)) onPathSave?.(text, methodDraft)
    }
    // No view yet: nothing can be shaped, so the draft is saved as typed.
    if (pathView === null) { save(pathDraft); return }
    // The draft is already applied: its full text is the view's.
    if (pathDraft === pathView.path) { save(pathView.pathOrUrl); return }
    // A superseded apply (a later edit or Cancel) saves nothing.
    void pathState.applyDraft().then((applied) => { if (applied !== null) save(applied.pathOrUrl) }, () => undefined)
  }
  // Escape and Cancel drop every edit; the stored path and method return.
  const cancelPath = () => {
    pathState.cancel()
    setMethodDraft(step.method)
  }
  // The active environment is already in state - no extra fetch for its base URL.
  const baseUrl = environment?.baseUrl?.trim() || "(no base URL)"

  // The raw body's line wrap: a display preference, remembered per client.
  // On by default, like the other wrap toggles on the page.
  const [bodyWrap, setBodyWrap] = usePersistedState<"on" | "off">({
    page: "apiker",
    param: "wrap",
    defaultValue: "on",
    allowed: ["on", "off"],
  })

  return (
    <Card>
      <CardContent>
        <form className="flex flex-col gap-4" noValidate onSubmit={(e) => { e.preventDefault(); onSend() }}>
          <div className="flex flex-col gap-2">
            <p className="text-xs text-muted-foreground wrap-anywhere">{caption}</p>
            <div className="flex flex-wrap items-center gap-2">
              <div className="flex min-w-0 flex-1 basis-64 items-baseline gap-2 rounded-lg border bg-muted/30 px-3 py-1.5">
                {onPathSave !== undefined ? (
                  <MethodSelect value={methodDraft} onChange={setMethodDraft} />
                ) : (
                  <MethodBadge method={step.method} className="self-center" />
                )}
                {onPathSave !== undefined ? (
                  <div className="flex min-w-0 flex-1 flex-col gap-1">
                    <div className="flex min-w-0 items-center gap-2">
                      <Input
                        id="apiker-path-editor"
                        value={pathDraft}
                        onChange={(e) => setPathDraft(e.target.value)}
                        onBlur={() => { void pathState.applyDraft().catch(() => undefined) }}
                        onKeyDown={(e) => {
                          if (e.key === "Enter") { e.preventDefault(); void savePath() }
                          if (e.key === "Escape") { e.preventDefault(); cancelPath() }
                        }}
                        className="min-w-0 flex-1 font-mono text-xs"
                        aria-label="Stored path"
                      />
                      {dirty && (
                        <>
                          <Button type="button" variant="outline" size="sm" className="cursor-pointer shrink-0" onClick={() => void savePath()}>
                            Save
                          </Button>
                          <Button type="button" variant="ghost" size="sm" className="cursor-pointer shrink-0" onClick={cancelPath}>
                            Cancel
                          </Button>
                        </>
                      )}
                    </div>
                    <p className="truncate font-mono text-[11px] text-muted-foreground" title={baseUrl}>
                      Base: {baseUrl}
                    </p>
                    {pathState.error && <p className="text-xs text-destructive">{pathState.error}</p>}
                  </div>
                ) : (
                  <p className="min-w-0 font-mono text-xs wrap-anywhere">{url ?? previewUrl(step.pathOrUrl, inputs)}</p>
                )}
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
            {onPathSave !== undefined && (
              <p className="text-xs text-muted-foreground">
                The stored method and path are editable. Enter or Save stores them on the server; Escape or Cancel drops the edit; reimporting a spec file resets them.
              </p>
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

          <QueryParamsTable
            template={pathView?.pathOrUrl ?? step.pathOrUrl}
            inputs={inputs}
            onChange={onChange}
            params={pathView?.params ?? []}
            editable={onPathSave !== undefined}
            onParamsChange={(params) => { void pathState.applyRows(params).catch(() => undefined) }}
            queryInPath={queryInPath}
            onQueryInPathChange={onQueryInPathChange}
          />

          {showsBody(step) && (() => {
            // Beautify is offered only when the body already parses as JSON.
            const prettyBody = prettyJson(inputs.body)
            const isForm = inputs.bodyType === "urlencoded" || inputs.bodyType === "multipart"
            const setBodyType = (value: string | null) => {
              const next = value === null || value === "auto" ? null : value as ApikerBodyType
              const form = next === "urlencoded" || next === "multipart"
              onChange({
                ...inputs,
                bodyType: next,
                // A form starts with one row so there is something to type in.
                formFields: form && inputs.formFields.length === 0
                  ? [{ name: "", value: "", enabled: true, isFile: false }]
                  : inputs.formFields,
              })
            }
            return (
            <div className="grid gap-2">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Label htmlFor="apiker-body-type">Body</Label>
                  <Select value={inputs.bodyType ?? "auto"} onValueChange={setBodyType}>
                    <SelectTrigger id="apiker-body-type" className="w-48 cursor-pointer" aria-label="Body type">
                      <SelectValue>
                        {() => BODY_TYPE_OPTIONS.find((option) => option.value === (inputs.bodyType ?? "auto"))?.label}
                      </SelectValue>
                    </SelectTrigger>
                    <SelectContent>
                      {BODY_TYPE_OPTIONS.map((option) => (
                        <SelectItem key={option.value} value={option.value} className="cursor-pointer">
                          {option.label}
                        </SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </div>
                {!isForm && (
                  <>
                    <Label className="flex cursor-pointer items-center gap-1.5 text-xs font-normal text-muted-foreground">
                      <Checkbox
                        checked={bodyWrap === "on"}
                        onCheckedChange={(on) => setBodyWrap(on ? "on" : "off")}
                        aria-label="Word wrap"
                      />
                      Wrap
                    </Label>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      className="cursor-pointer gap-1.5"
                      disabled={prettyBody === null}
                      title={prettyBody === null ? "The body is not valid JSON" : "Format the JSON body"}
                      onClick={() => { if (prettyBody !== null) onChange({ ...inputs, body: prettyBody }) }}
                    >
                      <Braces aria-hidden="true" /> Beautify
                    </Button>
                  </>
                )}
              </div>
              {isForm && (
                <FormFieldsTable
                  inputs={inputs}
                  onChange={onChange}
                  allowFiles={inputs.bodyType === "multipart"}
                />
              )}
              {/* A form without rows yet keeps the raw body visible: with no
                  fields, that text is exactly what gets sent. */}
              {(!isForm || (inputs.formFields.length === 0 && inputs.body !== "")) && (
                <>
                  <CodeEditor
                    label="Request body"
                    height={240}
                    value={inputs.body}
                    wrap={bodyWrap === "on"}
                    onChange={(body) => onChange({ ...inputs, body })}
                    onSubmit={() => { if (!sending && url !== null && missing.length === 0) onSend() }}
                  />
                  <p className="text-xs text-muted-foreground">Ctrl+Enter sends.</p>
                </>
              )}
            </div>
            )
          })()}

          <p className="text-xs text-muted-foreground">These values are saved on the server with this tab.</p>
        </form>
      </CardContent>
    </Card>
  )
}
