# Apiker form request bodies (urlencoded and multipart)

Date: 2026-12-15
Status: Approved by lead; implementation follows this spec.

## Problem

An Apiker request body is one text string. The executor guesses `application/json`
when the text parses as JSON and `text/plain` otherwise. That cannot express a
form post (`application/x-www-form-urlencoded`) as fields, and cannot send
`multipart/form-data` at all (parts, boundary, file uploads). Importing
`curl -F` loses the form fields, and the curl preview cannot show them.

## Scope

- Request body kinds: `json`, `text`, `urlencoded`, `multipart`.
- A field model: name, value, enabled, and (multipart only) file.
- The stored request, the per-tab inputs and presets all carry the body kind
  and fields, and old data keeps working.
- The executor sends each kind with the matching content type.
- The curl preview shows an equivalent command; the curl import maps
  `-d/--data/--data-raw/--data-binary`, `--data-urlencode` and `-F/--form`
  (including `@file`) onto the same model.
- The MCP run tool accepts the body kind and fields.
- The dashboard body editor edits fields as rows.

Out of scope: Postman `formdata` import (it stays empty as today), uploading a
file whose content is read with `<file` curl syntax, and GraphQL bodies.

## Model

New in `Eling.Core.Apiker` (`ApikerBody.cs`):

```csharp
enum ApikerBodyType { Json, Text, UrlEncoded, Multipart }

sealed record ApikerFormField(
    string Name,
    string Value,
    bool Enabled = true,
    // Multipart only: Value is a path whose file is sent as this part.
    bool IsFile = false);
```

The enum serializes as a string (`JsonStringEnumConverter<ApikerBodyType>`), so
the snapshot stays readable.

`ApikerHttpStep` gains, at the end of its parameter list:

```csharp
ApikerBodyType? BodyType = null,
IReadOnlyList<ApikerFormField>? FormFields = null
```

A null `BodyType` is pre-form data, and keeps the old behavior exactly (JSON
content type when the text parses as JSON, else text). Old snapshots therefore
load and send unchanged. `FormFields` null and empty both mean "none".

`ApikerResolvedRequest` carries the effective `BodyType` and `FormFields` the
same way, and `ApikerPresetValues` does too, so a preset can restore a form body.

## Resolution

`ApikerRequestResolver.Resolve` gains optional `bodyType` and `formFields`
arguments. An explicit value (from the run call or a preset) replaces the stored
one; otherwise the step's value is used. `{{name}}` variables are substituted in
each enabled field's name and value, like the body text. Fields are not
otherwise validated here.

## Sending (`ApikerHttpExecutor`)

| BodyType | Content |
| --- | --- |
| null | `StringContent`; JSON if it parses, else text (unchanged) |
| `json` | `StringContent` as `application/json` |
| `text` | `StringContent` as `text/plain` |
| `urlencoded`, fields | `FormUrlEncodedContent` of the enabled fields |
| `urlencoded`, no fields | raw text as `application/x-www-form-urlencoded` |
| `multipart`, fields | `MultipartFormDataContent`; each enabled field is a string part, a file field is a stream part named after the file |
| `multipart`, no fields | raw text as `text/plain` (no boundary can be invented) |

A `Content-Type` header on the request still replaces the content's own, as
today. A file field that cannot be opened fails the run as `request_failed`
with its message; no partial request is sent.

## Curl

Preview (`ApikerCurlBuilder`):

- `multipart` with fields: one `-F 'name=value'`, or `-F 'name=@path'` for a file.
- `urlencoded` with fields: one `-d 'a=1&b=2'` encoded exactly as
  `FormUrlEncodedContent` encodes (percent-encoding, `+` for a space).
- anything else with text: `--data-raw` as today.

Import (`ApikerCurlParser`):

- `-d`, `--data`, `--data-raw`, `--data-binary` set the raw text and
  `urlencoded` (curl's own default content type for them). Repeated flags are
  joined with `&`, as curl concatenates them.
- `--data-urlencode name=value` adds an enabled field; other forms (`name@file`,
  a bare value) are appended to the raw text.
- `-F`, `--form name=value` adds a field, `name=@path` a file field, and any
  `-F` makes the body `multipart`. A `<path` value is kept as literal text (a
  documented limitation). When both data and form flags are present, the form
  fields win.

The parsed step keeps the same shape the dialog and the Scratchpad store.

## MCP and REST

- `apiker_run` gains `bodyType` (`json|text|urlencoded|multipart`) and
  `formFields` (array of `{ name, value, enabled?, file? }`); both override the
  stored/preset values for that call.
- `POST /api/apiker/run` and `/run/curl` take the same two optional properties
  through `ApikerRunRequest`.
- `apiker_import_curl` and the dashboard import need no change: they save the
  parsed step, which now carries the fields.

## Dashboard

`RequestInputs` gains `bodyType` (null = auto) and `formFields` rows. The stored
inputs JSON keeps them (`parseStoredInputs` drops malformed entries and defaults
missing ones, so an old tab loads as before). `buildRun` sends both to the run
and preview endpoints.

The request panel shows a body-type select beside the Body label:

- Auto, JSON, Text: the existing Monaco editor and Beautify (Beautify stays
  JSON-only).
- Form URL-encoded, Multipart: a row table - enabled checkbox, name, value,
  remove - plus an add row, and a file checkbox per row for multipart. The
  editor is hidden while a form kind is chosen, because the rows are the body.

## Tests

- Core: old snapshot JSON without the new properties loads with nulls and sends
  as before; a round trip keeps the type and fields; preset merge reads/overrides
  them; executor content per kind (form encoded pairs, multipart boundary and
  parts, a file part); curl preview and parser for each flag; resolver
  substitution in fields.
- Backend: the run tool accepts bodyType/formFields and a preset restores them.
- Dashboard: `request-inputs` round-trips the new keys, drops malformed ones,
  and `buildRun` passes them.

## Implementation (2026-12-16)

Shipped on main:

- `e48deca` docs(apiker): form request bodies spec and plan
- `454c056` feat(apiker): form body model and preset inputs
- `6d3b7e0` feat(apiker): send and render form bodies
- `91abfd2` feat(apiker): form body inputs for the run tool and presets
- `60129fd` feat(apiker): edit form bodies in the dashboard
- `1f9d784` feat(apiker): show spec source URLs inline at full panel width (the small
  OpenAPI source request that came in alongside)

One deviation from the file list above: the code-organization convention forbids several
top-level types in one file, so `ApikerBody.cs` holds only the enum and `ApikerFormField`;
`ApikerBodyTypes.cs` holds the wire names and `ApikerBodyTypeJsonConverter.cs` the converter.

Verification: Core Apiker tests 125/125 pass and dashboard Apiker tests 104/104 pass on the
final tree. The full backend Apiker suite could not run at the end because another session's
in-flight web push change leaves `IWebPushSubscriptionStore` unregistered in the test host
(not this work); it passed 132/132 before that change landed.
