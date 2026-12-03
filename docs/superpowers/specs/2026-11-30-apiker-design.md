# Apiker Design Specification

- **Date:** 2026-11-30
- **Status:** Approved (2026-11-30)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`, `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-11-12-curl-openapi-tools-design.md`. The HTTP executor rules, response caps, redirect handling, host-policy shape, and the "environment overrides the spec's base URL" decision are inherited and restated in §3.4. Its generic `curl` / `openapi_*` tool surface and its separate Network page are **superseded by this spec** and are not built; Apiker is the first implementation of HTTP access in eling-agent. Pre/post processors (script or DB operation) are a later phase and are anticipated by the step model in §3.2.

---

## 1. Overview & Scope

Apiker is an HTTP-client-style workspace inside eling-agent. A user builds a **tree of modules**, imports an OpenAPI 3 JSON document into a module, and gets a set of named requests that an agent can discover and execute. A separate **Scratchpad** holds requests imported from raw `curl` commands and is not attached to any module. Environment configuration is user-owned and overrides the base URL coming from a spec. URL-sourced imports can be re-run on a schedule. Everything is managed from one dashboard page and exposed to agents through MCP tools.

The reason for a separate subsystem rather than extending the approved 2026-11-12 design in place: that design explicitly forbids turning the OpenAPI readers into an execution engine and has no concept of a module tree, a scratchpad, or scheduling. Apiker deliberately adds all three, so the two designs must stay separate to remain honest.

### 1.1 In scope (this phase)

**Entities and model**

- `ApikerModule` — id, name, nullable parent id, optional description, sort order, timestamps; forms a tree with a cycle guard and a depth cap of 10
- `ApikerRequest` — id, owning module id, name unique within the module (case-insensitive), ordered `steps`, source (`openapi` or `manual`), source spec id / operation id, timestamps
- `ApikerStep` — v1 has exactly one kind, `http`: method, path-or-URL, headers, body; later phases add `script` and `db` kinds without changing the run-result contract
- `ApikerEnvironment` — id, module id, name unique per module, base URL, default headers, `isDefault`, timestamps; inherited from the nearest ancestor module unless overridden
- `ApikerSpecSource` — id, module id, source kind (`url` or `file`), URL or original file name, payload file, title/version/operation count, schedule fields (`enabled`, `intervalMinutes`, `nextRunAt`, `lastRunAt`, `lastStatus`, `lastError`), timestamps
- `ApikerScratchEntry` — id, name, steps, timestamps; the Scratchpad is a single user-scope root, not a module
- `ApikerConfig` — timeout, max response bytes, max redirects, and optional host allow/block rules

**Parsing and execution**

- `ApikerCurlParser` — pure string parser for a supported `curl` subset (`-X/--request`, `-H/--header`, `-d/--data`, `--data-raw`, `--data-binary`, quoted values, backslash continuations, bare URL); returns a normalized step plus a list of unsupported flags; never invokes a shell or a process
- `ApikerOpenApiImporter` — JSON only, OpenAPI 3.x only, internal `$ref` left raw; converts each operation into one named `ApikerRequest` (name from `operationId`, fallback `METHOD /path`), preserving method, path, path/query placeholders, and an example body when present
- `ApikerRequestResolver` — chooses the environment (explicit name → module default → nearest ancestor default), combines base URL with the request path, applies `{{variable}}` substitution from run parameters
- `ApikerHttpExecutor` — shared `HttpClient`, manual redirect handling with per-hop host re-validation, response and timeout caps, non-2xx returned as a result rather than an error

**Storage and background work**

- `JsonApikerStore` — data-root `apiker/apiker.json` index plus one payload file per spec source; temp-file + replace writes, stamp-based cross-process refresh, corrupt file → last good snapshot
- `ApikerConfigStore` — same persistence shape as the other config stores
- `ApikerImportScheduler` — `BackgroundService` in `Eling.Backend`; checks due URL sources every 60 seconds, single-flight per source, records run status and errors; a re-import replaces only requests owned by that spec source

**REST routes** (all under `/api/apiker`, standard envelope)

- `GET /api/apiker/tree`
- `POST /api/apiker/modules`, `PUT /api/apiker/modules/{id}`, `DELETE /api/apiker/modules/{id}`, `GET /api/apiker/modules/{id}`
- `POST /api/apiker/modules/{id}/import/openapi` (`multipart/form-data`: `url` or `file`)
- `GET/PUT /api/apiker/modules/{id}/environments`
- `GET /api/apiker/spec-sources/{id}`, `PUT /api/apiker/spec-sources/{id}/schedule`, `POST /api/apiker/spec-sources/{id}/refresh`
- `POST /api/apiker/scratchpad/parse`, `POST /api/apiker/scratchpad`, `GET/DELETE /api/apiker/scratchpad/{id}`
- `POST /api/apiker/run`
- `GET/PUT /api/apiker/config`

**MCP tools** (new `apiker` tool group, enabled by default, listed in `ToolCatalog` and `ServerInstructions`)

- `apiker_modules` — module tree as **ids and names only** (no description, no counts, no config), read-only
- `apiker_requests` — **names and ids only** of requests in a module or the Scratchpad, filter by name, read-only; no method, path, headers, or body
- `apiker_specs` — spec source ids/names and schedule status, read-only; no header values
- `apiker_run` — executes a request by id or by module + name, with optional `env`, a per-call `body` override, a `query` parameter map, `variables`, and cap overrides; the agent never receives the stored URL, headers, or body of the request it ran
- `apiker_import_curl` — parses a `curl` command and saves it into the Scratchpad

**Dashboard and tests**

- Route `/dashboard/apiker`: tree sidebar (modules + Scratchpad root), detail panel (request table, environment editor, spec source and schedule card, run console), import dialogs, and a settings card for `ApikerConfig`; the detail panel's open state persists through `src/lib/persisted-state.ts`
- Core unit tests: tree cycle/depth rules, curl parser, OpenAPI importer, env resolution and variable substitution, host policy, response caps, store sanitize and corrupt-file recovery
- Backend tests: every REST route's happy path and validation failures, MCP tool envelopes, scheduler due/single-flight/error behavior
- Audit actions named after the MCP tools; runs record module/request id, environment name, status, and outcome — never header values, bodies, or the query string

### 1.2 Out of scope (this phase)

- **Pre/post processors (script or DB operation)** — explicitly deferred by the user; the `steps` list is the extension point so adding processor kinds later does not change the tree, env, or run-result contracts. Building them now would double the execution engine before the request model is proven.
- **Swagger 2.0 and YAML documents** — JSON OpenAPI 3.x only. Supporting 2.0 would require a second schema reader; YAML would require a parser dependency this phase does not take on.
- **Importing third-party API collection formats** — only raw `curl` strings and OpenAPI JSON are in scope; collection formats need their own schema work.
- **The generic `curl` tool, `openapi_*` tools, and Network page from the 2026-11-12 design** — superseded; Apiker owns these capabilities. Building both would produce two overlapping tool surfaces and two config homes.
- **Request-level auth flows, cookie jars, multipart request bodies, streaming, proxies** — headers cover auth tokens; the other items are transport features with no requested use case.
- **Sharing modules between users or workspaces** — the store is user-scope, matching the other config stores; a shared registry would need a different persistence and permission model.
- **Editing an imported spec's payload** — the payload is an immutable snapshot; refresh replaces it wholesale. Editing would blur the line between spec-derived and manual requests.
- **Multi-process scheduler coordination** — single-flight is per backend process; this machine runs one backend. A distributed lock is not justified by the current deployment.

---

## 2. Approaches considered

- **A — Implement the approved 2026-11-12 design first, then add Apiker on top.** Reuses the approved reader/client decisions verbatim and leaves no orphan spec. Rejected: it means building a generic `curl` tool, four OpenAPI tools, a Network page, and a Tools-page group that Apiker does not need, before adding the module tree, Scratchpad, and scheduling. Two projects in one, with overlapping tool surfaces.
- **B — Apiker as one self-contained subsystem; 2026-11-12 superseded (chosen).** Inherit the technical rules from the approved design but keep one model, one store, one dashboard page, and one tool group. Costs a fresh spec reader and executor, but gives a clean boundary and room for the deferred processors. The prior spec is marked superseded in §1 and in its own status line when this design is approved.
- **C — Orchestrate over `shell_execute` + the `curl` binary.** Rejected: `shell_execute` is RCE-equivalent and disabled by default, so it cannot be a foundation; parsing shell command lines would also inherit quoting and injection hazards.

---

## 3. Architecture

### 3.1 File layout

```
Eling.Core/Apiker/
  ApikerModels.cs          # records in §3.2, source-generated JSON metadata
  ApikerTree.cs            # parent/child helpers, cycle guard, depth cap
  ApikerCurlParser.cs
  ApikerOpenApiImporter.cs
  ApikerRequestResolver.cs
  ApikerHttpExecutor.cs    # inherited HTTP rules from §3.4
  ApikerHostPolicy.cs
Eling.Backend/Apiker/
  JsonApikerStore.cs
  ApikerConfigStore.cs
  ApikerImportScheduler.cs
  ApikerEndpoints.cs
  Mcp/Tools/ApikerTools.cs
  Bootstrap wiring          # DashboardRoutes, McpServiceExtensions, ToolCatalog, ServerInstructions
src/frontend/Eling.Dashboard/src/app/dashboard/apiker/
  page.tsx, Apiker.tsx, ModuleTree.tsx, ModuleDetail.tsx,
  EnvironmentEditor.tsx, SpecSourceCard.tsx, ScratchpadPanel.tsx,
  RunConsole.tsx, ImportDialog.tsx, apiker-client.ts
tests/Eling.Core.Tests/Apiker/
tests/Eling.Backend.Tests/Apiker/
```

### 3.2 Model details

`ApikerModule.ParentId` is nullable; a module with no parent is a root. Moving a module checks that the new parent is not itself or a descendant, and that the resulting depth stays at or below 10. Deleting a module cascades to its child modules, requests, environments, and spec sources, and deletes the spec payload files; the dashboard confirmation states the subtree size.

`ApikerRequest.Steps` is an ordered list, but v1 accepts exactly one `http` step. The run result is defined independently of step kinds, so `script` and `db` steps can be appended in a later phase. Generated requests keep `SpecSourceId` and `OperationId`; manual requests have both null. A re-import replaces generated requests for that source and leaves manual requests in the module untouched. To preserve an edited generated request, the user first copies it into a manual request.

Environment resolution order: an explicit `env` run parameter; the owning module's default environment; the nearest ancestor module's default environment; otherwise no environment (the request must then carry an absolute URL). The effective base URL and default headers are applied internally by `apiker_run` and are **never returned to agents**; an environment is an identifier to select, not data to read.

**Builder calls (2026-11-30):**

- **Base URL join:** trim trailing `/` from the base URL and leading `/` from the request path, then join with one `/`, so `https://api.example.com/v1` + `/users` becomes `https://api.example.com/v1/users`. A request whose path is already absolute (`http://` / `https://`) wins and ignores the environment. Concatenation was chosen over `Uri` resolution because resolution would discard the `/v1` prefix.
- **Variable substitution:** `{{name}}` is replaced in the effective URL, header values, and body — not in names or in stored index fields. Missing variables are left verbatim so the failure is visible rather than silently becoming an empty string.
- **Name collisions:** duplicate `operationId`s in one spec, or a generated name colliding case-insensitively with an existing manual request, get a `-2`, `-3`, … suffix. A generated import never overwrites, renames, or deletes a manual request; the collision is reported in the import result.

**Confirmed by the user (2026-11-30): agents address items and supply inputs; users own the plumbing.** An agent's job is to hit a named item in a named module with ordinary business inputs, like any API tool — it does not need to manage method, path, base URL, or headers. Header **names** may be discoverable in tool metadata, as with ordinary API tools, but their **values** are configured by the user and applied automatically. This **reverses** the 2026-11-12 decision to return the selected environment's full `defaultHeaders` to agents: values now stay in the dashboard, and the MCP read tools project ids and names only. The agent **can** supply values at call time: `apiker_run` accepts a `body` override (replaces the step body for that one run), a `query` map (merged into the URL query string, taking precedence over placeholders from the spec), and `variables` (drive `{{name}}` substitutions). All three are per-call inputs — never persisted to the module, never echoed back as stored content — and `apiker_run` applies the environment internally, returning the HTTP outcome.

### 3.3 Storage

`apiker/apiker.json` under the data root (`~/.local/share/eling`; no migration from the former `config/apiker/`, the feature was not yet released) holds modules, requests, environments, scratch entries, and spec-source metadata. `apiker/payloads/<spec-source-id>.json` holds the raw imported document. Writes are temp-file + move/replace; reads refresh on a `LastWriteTimeUtc` + length stamp so the dashboard and each MCP host see each other's edits; a corrupt index falls back to the last good in-memory snapshot. Scratchpad entries live in the same index under a fixed root key, not as modules.

Environment default headers may contain tokens and are stored in plaintext by design, matching the 2026-11-12 environment decision. They are visible in the dashboard's own configuration page and are never returned by `apiker_modules`, `apiker_requests`, `apiker_specs`, or `apiker_run`.

### 3.4 HTTP executor rules inherited from the 2026-11-12 design

- Only `http`/`https`; anything else is `invalid_argument` before any network I/O.
- Redirects followed for 301/302/303/307/308 with `Location`; 303 and 301/302 on non-GET switch to GET and drop the body; 307/308 preserve method and body; cap exceeded returns the last 3xx with `redirectLimitExceeded: true`.
- Every hop is re-validated against host rules; on a cross-host redirect, `Authorization`, `Cookie`, and `Proxy-Authorization` are dropped.
- Defaults: timeout 30 s, max response body 262144 bytes, max redirects 5; overrides are clamped to `[1000, 600000]` ms, `[1024, 10485760]` bytes, and `[0, 20]`.
- Binary bodies are reported as metadata with `body: null`; JSON bodies are normalized when they parse. A non-2xx status is a result, not an error.
- Logging uses method + host + path + status + duration only — never the query string.

### 3.5 Curl parser and OpenAPI importer

The curl parser is a string parser, not a shell: it tokenizes quoted values and backslash continuations, recognizes the flags listed in §1.1, and returns both the normalized step and the unsupported flags it saw, so the dashboard can show them before saving. A bare URL becomes a GET. Unknown flags never abort parsing and are never executed.

The importer reads the JSON document with `System.Text.Json`, requires an `openapi` field starting with `3.`, and rejects `swagger` with `unsupported_version`. Each `paths` entry × HTTP method becomes one request. Path parameters stay as `{name}` placeholders; query parameters become `{{name}}` placeholders in the path; an example from `requestBody.content.*.example` seeds the body. Internal `$ref` values are left raw rather than fetched. Over a 4 MB payload cap the import fails with `spec_too_large`. **Builder call on `servers:`:** absolute http/https server URLs seed environments only when the target module has no environments at all at first import (name from description, otherwise `env-1`, `env-2`, …; first one default). Relative servers are skipped. Re-import and schedule refreshes never create or overwrite environments — once the user owns environments, the spec is read-only for them.

### 3.6 Scheduler

`ApikerImportScheduler` wakes every 60 seconds, selects URL-sourced spec sources with `ScheduleEnabled == true` and `NextRunAt <= now`, and refreshes them through the same importer used by `POST /refresh`. One source cannot be refreshed twice concurrently (per-source single-flight). A successful run advances `LastRunAt`, sets `LastStatus = ok`, and computes `NextRunAt` from `IntervalMinutes` (minimum 60). A failed run records `LastStatus = error` and `LastError`, and still sets a retry `NextRunAt` at least 60 minutes out so a broken URL cannot busy-loop. Disabling a schedule clears `NextRunAt`. **Builder call:** unlike a user-initiated import, an unattended scheduler refresh is subject to the same host rules and response caps as an agent run — the inherited exemption exists because the user personally pasted the URL, which is not true on a timer. A refusal is recorded in `LastError`.

### 3.7 MCP ↔ REST mapping

| MCP tool | REST route | Notes |
|---|---|---|
| `apiker_modules` | `GET /api/apiker/tree` projected | ids and names only — no counts or config |
| `apiker_requests` | `GET /api/apiker/modules/{id}` / Scratchpad list, projected | names and ids only; name filter server-side |
| `apiker_specs` | `GET /api/apiker/spec-sources/{id}` projected | id/name and schedule status only |
| `apiker_run` | `POST /api/apiker/run` | same envelope and caps; accepts `body`, `query`, `variables` per call; applies env internally, returns no stored contents |
| `apiker_import_curl` | `POST /api/apiker/scratchpad/parse` + `POST /api/apiker/scratchpad` | one tool call performs both; unsupported flags are returned as a warning |

Management routes (module create/move/delete, environment edits, schedule edits, config) stay dashboard-only. Agents discover and execute; they do not restructure the workspace, matching the ownership rule already used for OpenAPI specs and skills.

### 3.8 Dashboard

One page at `/dashboard/apiker` with a tree on the left (modules plus a fixed Scratchpad root) and a detail panel on the right. Creating a module opens a dialog with name, optional description, and a parent-module picker (blank = root). The detail panel shows requests, an environment editor (base URL, default headers, set-as-default, delete), a spec-source card (source, title/version, operation count, last import, schedule switch and interval), and a run console showing status, headers, and capped body. The Scratchpad root shows imported curl entries with a paste-and-import dialog. The detail panel's open/closed state persists via the shared hook, per the standing master-detail rule.

---

## 4. Implementation phases

| # | Phase | Verification |
|---|---|---|
| 1 | Models, tree helpers, JSON store, config store | Targeted `Eling.Core.Tests`/`Eling.Backend.Tests` for cycle/depth, sanitize, corrupt-file recovery. Global rule: changed-file tests only, never the full suite. |
| 2 | Curl parser, OpenAPI importer, module/import REST routes | Targeted parser and importer tests; endpoint tests for validation failures (`invalid_spec`, `unsupported_version`, `spec_too_large`, `name_taken`). |
| 3 | Environment resolution, request resolver, HTTP executor, `POST /api/apiker/run` | Executor tests inherited from §3.4; resolver tests for inheritance, default selection, and variable substitution. No network in tests. |
| 4 | Scratchpad parse/create/list/delete routes and `apiker_import_curl` | Parser tests for each supported flag and an unsupported-flag warning; MCP envelope test. |
| 5 | Scheduler, spec-schedule routes, `apiker_*` tools, audit actions, catalog/instructions wiring | Scheduler due/single-flight/error tests; tool catalog test asserting the five names; audit action pin. |
| 6 | Dashboard page and tree/detail persistence | `pnpm --filter eling-dashboard exec tsc --noEmit` (clean); grep-parity review against existing pages. Do **not** run `pnpm build` while the 4427 dev server owns `.next/`. |

Each phase is committed separately, with the commit-lease gate observed before staging. Backend-layer commits run the hook's backend checks.

**Shipped 2026-11-30:** phases 1–6 are implemented in the working tree. Verification actually run: 40 targeted `Eling.Core.Tests` green (tree, curl parser, OpenAPI importer, resolver, host policy, executor) and 39 targeted `Eling.Backend.Tests` green (stores, endpoints, tools, plus the code-organization, field-naming, CLI-wrap and tool-catalog convention tests); `pnpm --filter eling-dashboard exec tsc --noEmit` clean. Deviations from the plan: the dashboard page is intentionally one client component (`Apiker.tsx`) plus a typed client, rather than the seven separate components the plan sketched; audit actions were not added as a separate constants file because the tools currently audit through no action constants; the scheduler is registered in `HttpLoop` owner mode rather than `DashboardServices`; and the spec-schedule error path records a generic `LastError` message rather than the upstream exception text. Commits are pending on the shared checkout: a sibling session's staged files occupy the git index, so the working tree holds the implementation until that clears.

---

## 5. Risks and open questions

- **Secrets at rest.** Environment headers can hold tokens and are plaintext in the user-scope config. This is inherited from 2026-11-12 and is a deliberate trade-off; MCP surfaces must never project the values. A test pins that no tool response includes a default header value.
- **Internal network reach.** The executor is unrestricted by default; host rules are an opt-in brake, as approved in 2026-11-12. The settings card must say so plainly.
- **Re-import replaces generated requests.** A user who edits a generated request loses the edit on refresh unless they copy it to a manual request first. The dashboard shows a warning next to generated rows; this is the simplest rule that keeps the spec snapshot authoritative.
- **Scheduler is per-process.** Two backend processes on the same config could both refresh a due source. Accepted for this machine's single-backend deployment; a distributed lock would be a separate design.
- **Open question — schedule granularity.** Proposal: minimum interval 60 minutes, scheduler tick 60 seconds. If the user needs shorter intervals, this is a one-line change to the minimum but a different load profile.
- **Open question — curl subset.** Proposal: the flags in §1.1 only, with unsupported flags reported as warnings. Broader flag support (cookies, `--user`, `--compressed`) is additive to the parser.
- **Open question — step extension point.** The `steps` list is designed to accept `script` and `db` kinds later. When the pre/post processor phase is designed, the run-result contract in §3.4 should be confirmed unchanged; if a processor needs to abort the chain, that decision belongs to that phase.
