# Apiker Header Enable/Disable Design Specification

- **Date:** 2026-12-05
- **Status:** Approved (2026-12-05)
- **Target Projects:** `src/backend`, `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-12-05-apiker-module-header-builder-design.md`; this adds an `enabled` flag on top of the module header builder.

---

## 1. Overview & Scope

Add a checkbox to every editable header row so a header can be temporarily disabled without deleting it. A disabled header stays stored and editable, but it is not sent when a request runs. Since `ApikerHeader` is shared by module headers, environment headers, and request-step headers, the flag lives on `ApikerHeader` itself and disabled entries are filtered out at resolution time.

### 1.1 In scope

- `ApikerHeader` gains `enabled`, defaulting to `true`; persisted JSON carries `enabled`, and stored JSON without the field reads back as `true`. No data migration.
- `ApikerRequestResolver.Resolve` drops `enabled == false` entries at every level (module chain, environment, step) before merging; a disabled nearer header no longer shadows a same-named inherited header. `LastOfEachName` behavior for enabled headers is unchanged.
- Module-level rows in `ModuleHeaders` get a shadcn `Checkbox`, accessible name, keyboard operable; a disabled row is visually dimmed but still editable; validation and empty-row rules are unchanged (a disabled row still needs a name if it has content, a completely empty row is still ignored).
- `HeaderDraft` gains `enabled`; `headersToDraft`, `draftToHeaders`, `draftIsDirty` round-trip it; `inheritedHeaders` ignores disabled ancestor headers when computing `replaced`, and lists a disabled inherited header as not sent rather than active.

### 1.2 Out of scope

- Checkboxes on the Inherited panel; inherited headers are managed on the owning module.
- Request-step header editing in the dashboard; no per-call override of `enabled`.
- Environment checkbox UI; environments read/write `enabled` transparently with default `true`. The environment raw `Name: value` editor stays raw but round-trips `enabled`: a disabled env header is not re-enabled by saving an unrelated change (`parseHeaders(text, previous)` restores the prior flag by case-insensitive name; no visible marker in that editor).
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **`enabled` flag on `ApikerHeader`, filtered before merge. (Selected.)** Backward-compatible JSON, no parallel storage, one rule applied uniformly at resolution; disabled means "treat as absent".
2. **`enabled` flag, disabled still shadows inherited same-name.** More rules, more surprise; rejected.
3. **UI-only checkbox without persistence.** Reload resets state and nothing changes on the wire; rejected.
4. **Separate disabled-headers collection.** Larger surface, no benefit; rejected.

---

## 3. Design

Backend `Eling.Core.Apiker.ApikerHeader(string Name, string Value, bool Enabled = true)`; constructor default keeps existing constructors and JSON without `enabled` reading `true`. `Resolve` filters `Enabled` on module headers, environment headers, and step headers before `LastOfEachName`. Persisted JSON stays indented.

Frontend `ApikerHeader` type gains `enabled: boolean`, `HeaderDraft` gains `enabled`, outputs emit `enabled`, dirty check compares `name`, `value`, `enabled`, and `inheritedHeaders` counts only enabled entries. `ModuleHeaders` renders a first-cell `Checkbox`, keeps stable keys, dims disabled rows, clears errors on change, Save flow and remount-after-save unchanged.

---

## 4. Verification

- Unit tests: `header-text.test.ts` for `enabled` round-trip, dirty detection, empty-row rules, inherited `replaced` with disabled entries; backend tests for `Resolve` filtering disabled at each level and for JSON persistence defaulting `enabled` to `true`.
- `dotnet test` for changed backend tests; `tsc --noEmit` and `eslint` for changed frontend files; `pnpm --filter eling-dashboard exec tsc --noEmit`.
- Browser check at 1920x1080: toggle a header off, save, reload, confirm stored and not sent; toggle back on.

### Results (2026-12-05)

- Backend: `ApikerResolverTests` 20/20, `JsonApikerStoreTests` 8/8, `ApikerEndpointsTests` (`ModuleHeader_EnabledFalse_RoundTrips`) PASS. Full `Eling.Core.Tests` run: 1201/1202, one pre-existing unrelated failure in `MemoryMaintenanceServiceTests.RunAsync_Consolidate_WritesAgentContentToSurvivorAndSupersedesRest` on an uncommitted sibling change, not touched.
- Frontend: `header-text.test.ts` 18/18, `tsc --noEmit` clean, `eslint` clean on changed files.
- Browser 1920x1080: checkbox per module row, accessible name, keyboard-operable, dims inputs but stays editable, persists `enabled`, no console errors; test artifacts removed.
- Deviation: `PUT /api/apiker/modules/{id}` was rebuilding `ApikerHeader(name, value)` and dropping `Enabled`; fixed to pass `h.Enabled` through and pinned with `ModuleHeader_EnabledFalse_RoundTrips`.
- Persisted JSON stays PascalCase + indented; wire `enabled`; no migration.
