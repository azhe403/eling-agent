# Apiker Header Enable/Disable Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a checkbox per header row so a header can be disabled without deleting it; disabled headers stay stored and editable but are not sent when a request runs.

**Architecture:** `ApikerHeader` gains `Enabled` (default `true`) in `Eling.Core.Apiker`; `ApikerRequestResolver.Resolve` filters `Enabled == false` at every level (module chain, environment, step) before merging, so a disabled nearer header no longer shadows a same-named inherited one. Frontend `ApikerHeader`/`HeaderDraft` gain `enabled`, helpers round-trip it, and `ModuleHeaders` renders a shadcn `Checkbox`. Persisted JSON keeps PascalCase, indented, missing field reads `true`. No data migration.

**Tech Stack:** .NET 10, `Eling.Core`, `Eling.Backend`, xUnit; React 19 + Next.js 16, shadcn/ui (`Checkbox`, `Input`, `Button`), Vitest.

**Spec:** `docs/superpowers/specs/2026-12-05-apiker-header-enable-disable-design.md` (extends `docs/superpowers/specs/2026-12-05-apiker-module-header-builder-design.md`)

## Global Constraints

- Chat replies in Indonesian; code, docs, and commits in English.
- Do not commit unless the user explicitly asks; if asked, commit per layer with explicit `git add`, Eling commit lease, no `--no-verify`, then `pwsh scripts/clean-bin.ps1`.
- Run only tests touching changed files unless the user asks for the full suite.
- Never kill user processes; build to a separate output directory (`.bin-test`).
- Never use `eling_shell_execute`; use host-native shell.
- Use shadcn/ui components for form controls; action controls use `cursor-pointer`; icon-only buttons need `aria-label` and `aria-hidden` icon.
- Every persisted JSON file is written indented, never single-line.
- Backend conventions: no tuples; multi-parameter records chopped one parameter per line; every `catch` logs; external commands use CliWrap (not relevant here).
- Frontend dev server on 4427: never `pnpm build`; verify with `pnpm --filter eling-dashboard exec tsc --noEmit`.
- Playwright at viewport 1920x1080; one session; do not close/reload repeatedly.
- `HeaderDraft` rows keep stable local keys; removing a middle row must not corrupt others.
- Validation rules unchanged: a completely empty row is ignored; a non-empty row without a name is rejected; a value may contain `:`; a disabled row still needs a name if it has content.
- No em dash in UI copy.

## Review Focus

- **Stored JSON without `Enabled`.** Old `apiker.json` entries must read back as `enabled == true`, and round-trip must not invent disabled headers.
- **Disabled nearer header vs same-named inherited.** A disabled module/environment/step header is removed before merging, so it neither is sent nor shadows an inherited or environment header with the same name (case-insensitive).
- **Disabled row still dirty and still validated.** Toggling `enabled` marks the form dirty; a disabled empty row is still ignored, a disabled nameless row with content is still rejected.
- **Inherited `replaced`.** A disabled nearer or ancestor header must not mark an inherited header `replaced`; a disabled inherited header is shown as not sent, not active.
- **Case-only rename.** `X-A` → `x-a` on an enabled row counts as dirty and round-trips; `LastOfEachName` remains case-insensitive for enabled entries.

---

### Task 1: `ApikerHeader.Enabled` + resolver filtering (backend)

**Files:**
- Modify: `src/backend/Eling.Core/Apiker/ApikerModels.cs`
- Modify: `src/backend/Eling.Core/Apiker/ApikerRequestResolver.cs`
- Test: `tests/Eling.Core.Tests/Apiker/ApikerResolverTests.cs`
- Test: `tests/Eling.Backend.Tests/Apiker/JsonApikerStoreTests.cs`

**Interfaces:**
- Consumes: existing `ApikerHeader(string Name, string Value)`, `ApikerModule.Headers`, `ApikerEnvironment.Headers`, `ApikerHttpStep.Headers`, `ApikerRequestResolver.Resolve`
- Produces: `public sealed record ApikerHeader(string Name, string Value, bool Enabled = true);` (chopped one parameter per line); `Resolve` output `Headers` contains only `Enabled == true` entries.

- [x] **Step 1: Write failing tests**

Add to `ApikerResolverTests`:
- `Resolve_DisabledModuleHeader_IsNotSent`: `HeaderModule("m1", null, new ApikerHeader("X-A", "1", false))` → `result.Headers` empty.
- `Resolve_DisabledHeader_DoesNotShadowInherited`: root `X-A=root`, child `X-A=child,false` → `HeaderValue(result,"X-A") == "root"`, single `X-A`.
- `Resolve_DisabledEnvironmentHeader_IsNotSent`: env with `new ApikerHeader("X-A","env",false)` and no module header → no `X-A`.
- `Resolve_DisabledStepHeader_IsNotSent`: `RequestIn("m1", new ApikerHeader("X-A","step",false))` → no `X-A`.
- `ApikerHeader_Enabled_DefaultsToTrue`: `new ApikerHeader("n","v").Enabled` is `true`.

Add to `JsonApikerStoreTests` (match its style; if file absent create `JsonApikerStoreTests.cs` reading existing content first):
- `Header_WithoutEnabledField_ReadsAsTrue`: write `apiker.json` by hand with a module + `"Headers": [{ "Name": "X-A", "Value": "1" }]`, `Load`, assert `Enabled`.
- `Header_EnabledFalse_IsPersistedIndented`: `Update` module with `new ApikerHeader("X-A","1",false)`, assert file contains `"Enabled": false`, reload store assert `Enabled == false`, assert multi-line indented output.

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests --filter FullyQualifiedName~ApikerResolverTests --artifacts-path .bin-test`
Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~JsonApikerStoreTests --artifacts-path .bin-test`
Expected: FAIL (no `Enabled` member / tests not satisfied). Build errors count as failing.

- [x] **Step 3: Implement**

In `ApikerModels.cs`:

```csharp
public sealed record ApikerHeader(
    string Name,
    string Value,
    bool Enabled = true);
```

In `ApikerRequestResolver.Resolve`, filter each source:
- `headers.AddRange(module.Headers?.Where(h => h.Enabled) ?? []);`
- `if (env is not null) headers.AddRange(env.Headers.Where(h => h.Enabled));`
- `headers.AddRange(step.Headers.Where(h => h.Enabled));`

No changes to `LastOfEachName`, variable substitution, or `ApikerJsonContext`. Do not re-indent unrelated records.

- [x] **Step 4: Run tests to verify they pass**

Same two commands. Expected: PASS.

- [x] **Step 5: Frontend wire compatibility is unaffected**

No frontend change in this task. `tsc` not required yet.

---

### Task 2: Frontend `enabled` in `ApikerHeader` + `HeaderDraft` helpers

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/apiker-client.ts`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/header-text.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/header-text.test.ts`

**Interfaces:**
- Consumes: `ApikerHeader { name; value; enabled?: boolean }`, `HeaderDraft`
- Produces:
  - `export type HeaderDraft = { name: string; value: string; enabled: boolean }`
  - `headersToDraft(headers): HeaderDraft[]` normalizing `enabled ?? true`
  - `draftToHeaders(draft): ApikerHeader[] | string` emitting explicit `enabled` boolean; unchanged trim/skip/error rules
  - `draftIsDirty(stored, draft): boolean` comparing normalized `name`, `value`, `enabled`
  - `inheritedHeaders(...)`: `closer` contains only enabled names; disabled entries listed with `enabled: false`, `replaced` computed from enabled-only names
  - `InheritedGroup.headers` entries are `ApikerHeader & { replaced: boolean }`

Keep `parseHeaders` / `formatHeaders` output unchanged (environment raw editor stays `{name,value}`; `ApikerHeader.enabled` optional).

- [x] **Step 1: Write failing tests**

Add to `header-text.test.ts`:
- `headersToDraft` maps `{name,value}` → `enabled: true`, and `{name,value,enabled:false}` → `enabled: false`.
- `draftToHeaders` emits `enabled` (`true` default; `false` preserved); a disabled completely-empty row is still ignored; disabled nameless+value row still returns the name error.
- `draftIsDirty` returns `true` when only `enabled` differs; `false` when stored lacks `enabled` (≡ `true`) and draft has `enabled: true`; case-only name change is dirty.
- `inheritedHeaders`: disabled ancestor header does not mark `replaced`; disabled own header does not mark inherited `replaced`; disabled ancestor listed with `enabled: false`.
- existing `parseHeaders`/`formatHeaders` tests keep passing unchanged.

- [x] **Step 2: Run tests to verify they fail**

Use the repo Vitest `.mts` workaround targeting `header-text.test.ts`. Expected: FAIL.

- [x] **Step 3: Implement**

`apiker-client.ts`: `export type ApikerHeader = { name: string; value: string; enabled?: boolean }`.
`header-text.ts`: extend `HeaderDraft`, implement normalization, `inheritedHeaders` changes. Do not change `parseHeaders`/`formatHeaders` signatures.

- [x] **Step 4: Run tests to verify they pass**

Same command. Expected: PASS, existing tests included.

---

### Task 3: Checkbox in `ModuleHeaders`

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/ModuleHeaders.tsx`
- Adjusted in final review fix pass: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/EnvironmentForm.tsx`

**Interfaces:**
- Consumes: `HeaderDraft`, `draftToHeaders`, `draftIsDirty`, `headersToDraft`, `InheritedGroup`; shadcn `Checkbox`
- Produces: module Headers rows with leading enable checkbox; everything else unchanged.

- [x] **Step 1: Extend the draft rows**

`EditableHeader = HeaderDraft & { key: string }`; new rows append `{ key, name: "", value: "", enabled: true }`; `change(...)` unchanged; removing filters by key unchanged.

- [x] **Step 2: Render the checkbox**

Import `Checkbox` from `@/components/ui/checkbox`. Wrap in `Label className="cursor-pointer"` or render standalone `Checkbox` with `aria-label="Enable header"` (or `Enable header <name>` when named). Pattern in repo: `onCheckedChange={(checked) => ...}`. Grid becomes `grid-cols-[auto_minmax(0,1fr)_minmax(0,1.5fr)_auto]`. Header row `<span />` added for the new first column. Disabled rows: `opacity-60` on that row's inputs only (name/value still editable), not on the checkbox.

- [x] **Step 3: Keep Save/dirty unchanged**

`draftToHeaders`/`draftIsDirty` already account for `enabled` (Task 2). Save flow, failure area, remount-after-save unchanged. Add short hint text if needed; no em dash.

- [x] **Step 4: Inherited panel**

Read-only; reflect Task 2 `inheritedHeaders` output; disabled inherited entries rendered dimmed with a `disabled` note; no checkbox here. Existing `replaced` rendering kept.

- [x] **Step 5: Verify types, lint, tests**

Run:
`pnpm exec tsc --noEmit`
`pnpm exec eslint src/app/dashboard/apiker/ModuleHeaders.tsx src/app/dashboard/apiker/header-text.ts src/app/dashboard/apiker/header-text.test.ts src/app/dashboard/apiker/apiker-client.ts`
Vitest targeted `header-text.test.ts`. Expected: clean.

---

### Task 4: Browser verification at 1920x1080 (one Playwright session)

**Files:** none.

- [x] **Step 1:** Open a module settings tab, Headers section.
- [x] **Step 2:** Confirm each "This module" row has an enable checkbox, checked; Inherited rows have none.
- [x] **Step 3:** Add a header with value containing `:`, toggle it off, Save, reload, confirm the row persists disabled.
- [x] **Step 4:** Confirm run behavior indirectly: disabled row not sent (code-level verified in Task 1; UI shows not-sent state).
- [x] **Step 5:** Toggle back on, Save, reload, confirm enabled. Remove a middle row still works. Inherited unchanged for enabled headers.
- [x] **Step 6:** Confirm no console errors; no `pnpm build`.

---

### Task 5: CHANGELOG + living docs

**Files:**
- Modify: `CHANGELOG.md`
- Modify: `docs/superpowers/specs/2026-12-05-apiker-module-header-builder-design.md`
- Reference: `docs/superpowers/specs/2026-12-05-apiker-header-enable-disable-design.md`

- [x] **Step 1:** Add a CHANGELOG entry (English, short): checkbox to enable/disable headers; disabled kept but not sent; `ApikerHeader.enabled`, default `true`, no migration.
- [x] **Step 2:** Update the header-builder spec: replace "no backend, persistence, or API contract changes" / "No change to ... executor's header precedence" with an amendment pointing at this change; mark checkbox in scope via link; record verification results and deviations.
- [x] **Step 3:** Tick checkboxes in `docs/superpowers/plans/2026-12-05-apiker-header-enable-disable.md` as each step completes.

---

## Self-Review

**Spec coverage:** `enabled` model + default `true` (T1), no migration (T1 persistence test), filter before merge incl. no-shadow (T1), checkbox + dim + editable (T3), `HeaderDraft.enabled` round-trip + dirty (T2), empty/nameless/colon rules unchanged (T2), inherited `replaced` enabled-only + disabled shown (T2/T3), scope out-of-scope respected (no inherited checkbox, no env checkbox, no request-step editor, no commit) (T3/T4), verification incl. browser 1920x1080 + no `pnpm build` (T4), CHANGELOG + living docs (T5).

**Step scan:** every step is one action with a checkable result; tests named; exact signatures given; no TBD.

**Type consistency:** `ApikerHeader.Enabled` (C#) ↔ `ApikerHeader.enabled` (TS); `HeaderDraft.enabled: boolean`; `draftToHeaders` returns `ApikerHeader[]`; `InheritedGroup.headers` `ApikerHeader & { replaced: boolean }`. `Checkbox onCheckedChange`. `EditableHeader` shape consistent with `ModuleHeaders`.

**Review Focus:** each line maps to a test in Task 1 or Task 2 (see above); pinned cases added.

**Proportion:** plan comparable to spec size; no full transcripts.

---

## Execution Handoff

Plan saved to `docs/superpowers/plans/2026-12-05-apiker-header-enable-disable.md`. Backend and frontend tasks share the `enabled` contract from Task 1/Task 2 interfaces; a mid-tier session suffices. No commits unless explicitly requested.





