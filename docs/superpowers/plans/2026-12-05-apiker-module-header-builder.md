# Apiker Module Header Builder Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the module Headers raw textarea with a key/value row builder that can add and remove headers.

**Architecture:** Keep `ApikerHeader[]` as the form draft and add pure helpers beside the existing header-text helpers for converting between stored headers and editable rows. `ModuleHeaders` renders shadcn inputs and keeps the existing save/dirty/inherited behavior. No backend or storage changes.

**Tech Stack:** React, Next.js 16 App Router, shadcn/ui `Input`/`Button`, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-05-apiker-module-header-builder-design.md`

## Global Constraints

- Use shadcn/ui components for form controls.
- Action controls use `cursor-pointer`.
- Chat replies in Indonesian; code, docs, and commits in English.
- Do not commit unless the user explicitly asks.
- Run only tests touching changed files unless the user asks for the full suite.
- Frontend verification uses a wide Playwright viewport unless testing responsive behavior.
- Keep one Playwright session; do not close or reload it repeatedly.

## Review Focus

- A new blank row must not become a stored header when Save is pressed.
- A row with a value but no name must be rejected with a visible error.
- Values containing `:` must be preserved exactly.
- Removing a middle row must not corrupt the remaining rows.
- Inherited headers must stay read-only and unchanged after saving.

---

### Task 1: Header draft helpers

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/header-text.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/header-text.test.ts`

**Interfaces:**
- Consumes: `ApikerHeader` from `./apiker-client`
- Produces:
  - `export type HeaderDraft = { name: string; value: string }`
  - `export function headersToDraft(headers: ApikerHeader[] | null | undefined): HeaderDraft[]`
  - `export function draftToHeaders(draft: HeaderDraft[]): ApikerHeader[] | string`
  - `export function draftIsDirty(stored: ApikerHeader[] | null | undefined, draft: HeaderDraft[]): boolean`

- [ ] **Step 1: Write failing tests**

Add tests asserting:
- `headersToDraft([{ name: "X-A", value: "a:b" }])` returns `[{ name: "X-A", value: "a:b" }]`
- `draftToHeaders([{ name: "", value: "" }])` returns `[]`
- `draftToHeaders([{ name: "", value: "orphan" }])` returns a string error containing "name"
- `draftToHeaders([{ name: "Authorization", value: "Bearer a:b" }])` returns the same header
- `draftIsDirty([{ name: "X-A", value: "1" }], [{ name: "X-A", value: "1" }])` returns `false`
- `draftIsDirty([{ name: "X-A", value: "1" }], [{ name: "X-A", value: "2" }])` returns `true`

- [ ] **Step 2: Run tests to verify they fail**

Run the Vitest `.mts` config workaround from the repo memory, targeting `header-text.test.ts`.
Expected: FAIL because the new helpers are not defined.

- [ ] **Step 3: Implement the helpers**

Implement the exact signatures in `header-text.ts`. `draftToHeaders` trims fields, skips fully blank rows, keeps colons inside values, and returns a readable error string when a non-blank row has no name. `draftIsDirty` compares `draftToHeaders` output with the stored headers by name and value.

- [ ] **Step 4: Run tests to verify they pass**

Run the same targeted command.
Expected: PASS with the new cases and the existing parser tests.

---

### Task 2: Builder UI in ModuleHeaders

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/ModuleHeaders.tsx`

**Interfaces:**
- Consumes: `headersToDraft`, `draftToHeaders`, `draftIsDirty`, `InheritedGroup` from `./header-text`; `apikerApi.updateModule`
- Produces: a module settings Headers section with row add/remove and Save.

- [ ] **Step 1: Replace textarea state with draft rows**

Initialize `useState<HeaderDraft[]>(() => headersToDraft(module.headers))`. Remove the `Textarea`, `formatHeaders`, and `parseHeaders` usage from this component.

- [ ] **Step 2: Render the builder**

For each draft row render name and value `Input` controls plus a remove `Button`. Add an `Add header` `Button` that appends `{ name: "", value: "" }`. Use row indexes only after save/remount; local focus behavior is sufficient, no new persisted state is needed.

- [ ] **Step 3: Wire save and dirty state**

`dirty` becomes `draftIsDirty(module.headers, draft)`. On submit call `draftToHeaders(draft)`; if it returns a string, show it in the existing failure area; otherwise send it as the `headers` argument to `apikerApi.updateModule`.

- [ ] **Step 4: Verify types and lint**

Run:
`pnpm exec tsc --noEmit`
`pnpm exec eslint src/app/dashboard/apiker/ModuleHeaders.tsx src/app/dashboard/apiker/header-text.ts src/app/dashboard/apiker/header-text.test.ts`
Expected: no output.

- [ ] **Step 5: Verify in browser at wide viewport**

Set viewport to 1920×1080. Open a module settings tab → Headers. Add a header with a value containing `:`, save, reload, and confirm the row is restored. Remove a middle row, save, and confirm the remaining rows are correct. Confirm the Inherited panel still reads the same.

- [ ] **Step 6: Commit only if asked**

Do not commit unless the user explicitly asks. If they ask, stage only the files touched by this plan plus the design/plan docs.
