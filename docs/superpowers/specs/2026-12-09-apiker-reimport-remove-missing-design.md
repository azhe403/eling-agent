# Apiker Reimport Remove-Missing Design Specification

- **Date:** 2026-12-09
- **Status:** Draft (waiting for approval)
- **Target Projects:** `Eling.Backend`, `src/frontend/Eling.Dashboard`, `tests/Eling.Backend.Tests`
- **Extends:** the Apiker spec binding and reimport path (`ApikerImportService`); this changes what a reimport does with requests no longer in the document.

---

## 1. Overview & Scope

`ApikerImportService.Merge` drops every generated request of the module and re-adds only what the new
document contains, so a reimport or a scheduled sync always deletes requests whose operation left
the spec. The user wants that deletion to be a choice, off by default: reimports keep the old
requests unless a per-spec-source switch asks for removal.

### 1.1 In scope

- `ApikerSpecSource` gains `bool RemoveMissing`, default `false`; stored JSON without the field
  reads `false`. No data migration.
- `Merge` matches drafts to previous generated requests by `OperationId` as today. With
  `RemoveMissing == false` the unmatched previous requests are kept unchanged (same id, name,
  folder, timestamps); with `true` they are dropped as today. Kept requests join the name set
  before the drafts are named, so a new draft can never reuse a kept name.
- When requests are removed, their presets are deleted too (`ApikerPresetsStore.DeleteForRequest`),
  so no preset is left pointing at a request that no longer exists.
- `PUT /api/apiker/spec-sources/{id}/remove-missing` with `{ "removeMissing": bool }` updates the
  switch; the dashboard's module Source section shows a checkbox for it (default unchecked), and
  both the manual Reimport and the scheduled refresh honour it.
- Tests: Merge keeps a stale request by default and drops it when the switch is on, a surviving
  request keeps its id, a removed request's presets disappear, the flag round-trips through the
  store, and the endpoint updates it.

### 1.2 Out of scope

- Marking kept requests as "not in the spec" in the tree; they stay ordinary requests.
- Cleaning `inputs.json` entries of removed requests; the dashboard already forgets a tab's inputs
  when the tab closes.
- The OpenAPI page of the network tool group (`ImportedSpecStore`); this is Apiker only.
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **Switch on `ApikerSpecSource`. (Selected.)** One setting per binding, shared by the manual
   Reimport and the scheduled sync, and it survives restarts with the rest of the source.
2. **A one-off checkbox on the Reimport action.** The scheduler would always keep, so the same
   button and the same sync would behave differently; no way to opt in for unattended runs.
3. **A global Apiker config switch.** Applies to every module at once; a module whose spec is
   pruned would force the switch on for modules that want to keep theirs.

---

## 3. Design

`ApikerSpecSource` gets `RemoveMissing` with a default so existing JSON stays valid; the store
already serializes the record, so no new file is involved. `Merge` takes the flag from `spec`:
after the draft loop, `previous`'s leftover queues are either appended to the kept list or
discarded. The removed ids are diffed before and after the update in `Bind`/`RefreshAsync` so the
preset cleanup stays outside the snapshot mutation. The endpoint mirrors the schedule endpoint's
shape, and the dashboard checkbox writes through it and reloads the module detail.

---

## 4. Verification

- `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~ApikerImportServiceTests`
  and the `ApikerEndpointsTests` filter.
- `pnpm --filter eling-dashboard exec tsc --noEmit` for the checkbox.

### Results

To be filled after implementation.
