# Apiker Preset Agent Tools Design Specification

- **Date:** 2026-12-07
- **Status:** Draft (waiting for approval)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`
- **Extends:** the Apiker agent tools (`docs/superpowers/specs/2026-11-30-apiker-design.md` §3.2) and the preset store (`ApikerPresetsStore`); this exposes presets to agents and lets `apiker_run` use one.

---

## 1. Overview & Scope

An agent can run Apiker requests but cannot see, save or reuse the presets a person keeps, and
`apiker_run` has no way to run with one. Add three tools mirroring the local preset surface and a
`preset` argument on `apiker_run`, so an agent can save a configuration once and run with it
repeatedly without ever reading its contents.

### 1.1 In scope

- `apiker_presets` (read): optional `requestId` and `name` filters; returns
  `[{ id, requestId, name }]` only - inputs are never returned.
- `apiker_save_preset` (write): `requestId`, `name`, `inputs` (a JSON object string in the
  dashboard input shape: `path`, `query`, `queryOff`, `extra`, `body`), and optional `presetId` to
  update an existing preset. The request must exist (module request or Scratchpad entry), the name
  must be non-blank, and the inputs must be a JSON object (`ApikerPresetsStore.CleanInputs`).
  Returns `{ id, requestId, name }`.
- `apiker_delete_preset` (write): `presetId`; returns `{ deleted: true }`, or a not-found error.
  Preset writes are local and need no approval, like `apiker_import_curl`.
- `apiker_run` gains `preset`: of the resolved request's presets, matched by id first, else by
  name (case-insensitive; the newest by `CreatedAt` when several share a name). Its inputs fill
  the call as defaults - `query` (minus `queryOff` names) plus `extra` pairs, `path` into
  variables, and `body` when non-empty - and explicit `query`, `variables` and `body` arguments
  override field by field. An unknown preset returns a `preset_not_found` result code.
- `ToolCatalog` gets the three tools in the Apiker group, and the catalog test's expected member
  list is updated.

### 1.2 Out of scope

- Approval for preset writes; they never leave the machine. `apiker_run` keeps its existing
  approval rule for non-GET methods.
- Preset use by the scheduler, the dashboard, or the MCP tools of the network group.
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **Three narrow tools plus a run argument. (Selected.)** Mirrors the REST surface, keeps each
   description honest, and matches the repo's one-capability-per-tool style.
2. **One multi-action `apiker_preset` tool with an `action` parameter.** Fewer catalog entries,
   but its schema becomes a union of every action's fields and the tools page cannot describe it
   plainly.
3. **Read-only list tool.** Leaves the agent unable to save or reuse what it learns; rejected by
   the user.

---

## 3. Design

- `ApikerPresetsTool` (list), `ApikerSavePresetTool` and `ApikerDeletePresetTool` live in
  `Eling.Backend/Mcp/Tools/`, take `JsonApikerStore` in the constructor like the existing Apiker
  tools, and go through `ApikerPresetsStore` for every read and write so the on-disk rules
  (indented JSON, atomic replace, one lock) stay in one place.
- Request existence is checked against the snapshot: `Requests` by id, else `ScratchEntries`.
- The preset merge is a pure helper in `Eling.Core.Apiker` (`ApikerPresetInputs.Merge`), so the
  run tool stays a thin orchestrator and the merge is unit-testable without a store:
  `Merge(string inputsJson, Dictionary<string, string>? query, Dictionary<string, string>? variables, string? body)`
  returns the effective query, variables and body.
- `apiker_run` resolves the request first, then the preset, merges, and resolves the request with
  the merged values; the approval gate still runs on the final resolved method.

---

## 4. Verification

- `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerPresetInputs`
  for the merge rules (queryOff drops a name, extra pairs append, explicit arguments win, empty
  preset body keeps the stored body).
- `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~ApikerToolsTests`
  for the list projection (no inputs in the JSON), the save/update round-trip, delete and
  run-with-preset.
- The `ToolCatalog` convention test stays green with the three new entries.

### Results (2026-12-07)

- Core: `ApikerPresetInputsTests` 5/5 (queryOff drops a name, extra pairs append, path becomes a variable, explicit arguments win, an empty preset body keeps the stored body, unreadable JSON throws); the whole Apiker filter 74/74.
- Backend: `ApikerToolsTests` 14/14 - the catalog holds the eight Apiker tools in declaration order, the list projection serializes no inputs, save creates then updates by id, an unknown request and a Scratchpad entry id are both covered, delete removes the preset, `Find` prefers an id and the newest name, and the run-preset resolution returns merged values and the `preset_not_found` / `invalid_preset` codes. The whole Apiker filter is 91/91.
- No deviation from the design.
