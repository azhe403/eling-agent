# Apiker Preset Sub Tabs Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Clicking an Apiker preset opens it as a second-level tab under its request's tab instead of overwriting the parent tab's inputs.

**Architecture:** Sub tabs are ordinary `OpenTab` entries carrying `parentId`; the main strip renders only top-level entries and a `PresetTabRow` inside the parent's content switches between `Request` (the parent's own inputs) and its open preset children. Every per-tab map (`inputsByTab`, `resultByTab`, `sendingTabs`) stays keyed by tab id, so isolation and persistence come from the existing machinery.

**Tech Stack:** Next.js dashboard (React + TypeScript), shadcn/ui, vitest, Playwright MCP for browser verification.

**Spec:** `docs/superpowers/specs/2026-12-07-apiker-preset-subtabs-design.md`

## Global Constraints

- Chat in Indonesian; code, comments, docs and commit messages in English.
- Persisted JSON stays indented; nothing new is persisted outside `inputs.json` and the tabs JSON.
- Use shadcn/ui components; Monaco (`CodeEditor`) for long text.
- Never create a git worktree; work in the main checkout on `main`.
- While the dev server runs on 4427, verify types with `pnpm --filter eling-dashboard exec tsc --noEmit`; never run `next build`.
- Every change gets a `CHANGELOG.md` entry under `[Unreleased]`.
- Do not commit without the user's explicit go-ahead; when committing, take the Eling commit lease first (`ttl_seconds` 900 because the hook runs the full suite), stage only task-owned files by explicit path, and never bypass hooks.

## Review Focus

1. Reload while a preset sub tab is active: the persisted active id must resolve back to a valid view, never a blank panel or an orphaned tab.
2. Deleting a preset whose sub tab is open: pill and view disappear together, no dangling tab id.
3. Reimport that removes or renames a request: its child sub tabs must close with it, never survive as orphans.
4. Closing the parent tab while a child is active: parent and children close, active id falls back to an existing tab.
5. Two presets with the same name or identical inputs: pills stay distinct by id, clicking one never activates the other.
6. A Scratchpad entry's sub tab: no module, so no environment selector, and Send still targets the entry id.

---

### Task 1: Sub tab model and pruning in `tabs-state.ts`

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/tabs-state.ts`
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/tabs-state.test.ts` (create)

**Interfaces:**
- Produces: `OpenTab` gains `parentId?: string`; `parseStoredTabs` keeps a child only when its parent is stored too, and drops `parentId` from entries that do not reference another stored tab; `pruneTabs(tabs, names, childNames, owners)` returns the tabs still meaningful after a reload with their names refreshed.

- [ ] **Step 1: Write the failing tests**

```ts
import { describe, expect, it } from "vitest"

import { parseStoredTabs, pruneTabs, serializeTabs } from "./tabs-state"

describe("parseStoredTabs with sub tabs", () => {
  it("round-trips a child tab under its parent", () => {
    const tabs = [
      { id: "req-1", name: "GET /orders", moduleId: "mod-1" },
      { id: "req-1::preset-1", name: "Big page", moduleId: "mod-1", parentId: "req-1" },
    ]
    expect(parseStoredTabs(serializeTabs(tabs))).toEqual(tabs)
  })

  it("drops a child whose parent is not stored", () => {
    const raw = JSON.stringify([{ id: "req-1::preset-1", name: "Big page", moduleId: "mod-1", parentId: "req-1" }])
    expect(parseStoredTabs(raw)).toEqual([])
  })

  it("drops a parentId that does not reference a stored tab", () => {
    const raw = JSON.stringify([{ id: "req-1", name: "GET /orders", moduleId: "mod-1", parentId: "req-404" }])
    expect(parseStoredTabs(raw)).toEqual([{ id: "req-1", name: "GET /orders", moduleId: "mod-1" }])
  })

  it("keeps two presets with the same name distinct by id", () => {
    const raw = JSON.stringify([
      { id: "req-1", name: "GET /orders", moduleId: "mod-1" },
      { id: "req-1::preset-1", name: "Same", moduleId: "mod-1", parentId: "req-1" },
      { id: "req-1::preset-2", name: "Same", moduleId: "mod-1", parentId: "req-1" },
    ])
    expect(parseStoredTabs(raw).map((t) => t.id)).toEqual(["req-1", "req-1::preset-1", "req-1::preset-2"])
  })
})

describe("pruneTabs", () => {
  const names = new Map([["req-1", "GET /orders renamed"]])
  const owners = new Map<string, string | null>([["req-1", "mod-1"]])

  it("renames children from the preset list", () => {
    const childNames = new Map([["req-1::preset-1", "New preset name"]])
    const tabs = [{ id: "req-1", name: "old", moduleId: "mod-1" }, { id: "req-1::preset-1", name: "old", moduleId: "mod-1", parentId: "req-1" }]
    expect(pruneTabs(tabs, names, childNames, owners).map((t) => t.name)).toEqual(["GET /orders renamed", "New preset name"])
  })

  it("closes a child whose preset is gone", () => {
    const tabs = [{ id: "req-1", name: "x", moduleId: "mod-1" }, { id: "req-1::preset-9", name: "gone", moduleId: "mod-1", parentId: "req-1" }]
    expect(pruneTabs(tabs, names, new Map(), owners).map((t) => t.id)).toEqual(["req-1"])
  })

  it("closes a child whose parent request was removed by a reimport", () => {
    const tabs = [{ id: "req-1::preset-1", name: "p", moduleId: "mod-1", parentId: "req-1" }]
    expect(pruneTabs(tabs, new Map(), new Map([["req-1::preset-1", "p"]]), new Map())).toEqual([])
  })
})
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/apiker/tabs-state.test.ts`
Expected: FAIL - `pruneTabs` is not exported and `parentId` is not kept.

- [ ] **Step 3: Implement `parentId` handling and `pruneTabs` in `tabs-state.ts`**

`OpenTab` gets `parentId?: string`. `parseStoredTabs` first validates entries as today, keeping `parentId` only when it is a string, then in a second pass drops children whose parent was not kept and strips `parentId` from entries whose parent is missing. `pruneTabs` keeps a top-level tab when `names.has(id)` (renamed from `names`), keeps a child when its preset is still known (`childNames.has(id)`) and its parent was kept (renamed from `childNames`, `moduleId` from `owners.get(parentId) ?? tab.moduleId`), and drops everything else.

- [ ] **Step 4: Run the tests to verify they pass**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/apiker/tabs-state.test.ts`
Expected: PASS (7 tests).

- [ ] **Step 5: Type check**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: no output.

---

### Task 2: `PresetTabRow` component

**Files:**
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/PresetTabRow.tsx`

**Interfaces:**
- Consumes: `OpenTab` from Task 1.
- Produces: `PresetTabRow({ children, activeId, onSelect, onClose }: { children: OpenTab[]; activeId: string | null; onSelect: (childId: string | null) => void; onClose: (childId: string) => void })` - renders `null` when there are no children; otherwise a second-level `Tabs` row whose first pill is `Request` (`value` `"main"`) followed by one pill per child with a close button.

- [ ] **Step 1: Write the component**

Nested `<Tabs value={activeId ?? "main"} onValueChange={(v) => onSelect(v === "main" ? null : String(v))}>` with `<TabsList variant="line">`, a `Request` trigger (`value="main"`), and one trigger per child (`value={child.id}`, label `child.name`) each followed by a ghost icon button with `aria-label={"Close " + child.name}` calling `onClose(child.id)`. Style like the main strip but smaller: `h-8`, `text-[11px]`, a left indent and a muted background so the level is visible.

- [ ] **Step 2: Type check**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: no output.

---

### Task 3: Open and switch sub tabs in `Apiker.tsx`

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/Apiker.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/PresetList.tsx` (rename `onApply` to `onOpen`)
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/RequestTree.tsx` and `ScratchpadTree.tsx` (rename `onApplyPreset` to `onOpenPreset`)

**Interfaces:**
- Consumes: `OpenTab.parentId`, `PresetTabRow`.
- Produces: `openPreset(preset: ApikerPreset): void` replaces `applyPreset`; `childTabId(requestId, presetId)` = `` `${requestId}::${presetId}` `` (local helper); `rootTab` derived from `activeTab`.

- [ ] **Step 1: Replace `applyPreset` with `openPreset`**

```ts
const openPreset = (preset: ApikerPreset) => {
  try {
    const parsed = JSON.parse(preset.inputs) as Record<string, unknown>
    // ...the existing per-field parsing builds RequestInputs...
    const childId = childTabId(preset.requestId, preset.id)
    // Seed the child's inputs once; keep whatever was edited there afterwards.
    setInputsByTab((prev) => prev[childId] ? prev : { ...prev, [childId]: inputs })
    const request = Object.values(requestsByModule).flat().find((r) => r.id === preset.requestId)
    const scratch = scratchpad.find((e) => e.id === preset.requestId)
    const parentModuleId = request?.moduleId ?? null
    if (request) openTab(request.id, request.name, request.moduleId)
    else if (scratch) openTab(scratch.id, scratch.name, null)
    setOpenTabs((prev) => prev.some((t) => t.id === childId)
      ? prev
      : [...prev, { id: childId, name: preset.name, moduleId: parentModuleId, parentId: preset.requestId }])
    setActiveTabId(childId)
  } catch {
    setError("Preset is not readable")
  }
}
```

- [ ] **Step 2: Derive the root tab**

After the `activeTab` declaration add `const rootTab = activeTab?.parentId ? openTabs.find((t) => t.id === activeTab.parentId) ?? activeTab : activeTab`.

- [ ] **Step 3: Resolve the active view and send target from `rootTab`**

`activeStep` resolves from `rootTab` (request id), not `activeTab.id`. `send` passes `rootTab.id` as the request id to `apikerApi.run` while `sendingTabs`/`resultByTab` stay keyed by `activeTab.id`.

- [ ] **Step 4: Render only top-level tabs in the strip**

`EndpointTabList` receives `openTabs.filter((t) => !t.parentId)`; the outer `<Tabs value={rootTab.id}>`; the `openTabs.map` skips entries with `parentId`.

- [ ] **Step 5: Insert `PresetTabRow` in the request content**

Above `RequestPanel`: `<PresetTabRow children={openTabs.filter((t) => t.parentId === tab.id)} activeId={activeTab.parentId === tab.id ? activeTab.id : null} onSelect={(childId) => setActiveTabId(childId ?? tab.id)} onClose={closeTab} />`. `RequestPanel` uses `activeInputs` (the child's when a child is active) and a caption of the root request name.

- [ ] **Step 6: Snapshot rule in `savePreset`**

```ts
const snapshotId = activeTab && (activeTab.id === requestId || activeTab.parentId === requestId)
  ? activeTab.id
  : requestId
const inputs = inputsByTab[snapshotId] ?? emptyInputs(storedBody(requestId))
```

- [ ] **Step 7: Rename callbacks through the tree components**

`PresetList` prop `onApply` -> `onOpen`; `RequestTree`/`ScratchpadTree` prop `onApplyPreset` -> `onOpenPreset`; `Apiker` passes `openPreset`. No behavior change in the tree itself.

- [ ] **Step 8: Type check**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: no output.

---

### Task 4: Keep sub tabs consistent across close, delete and reload

**Files:**
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/apiker/Apiker.tsx`

**Interfaces:**
- Consumes: `childTabId` from Task 3, `pruneTabs` from Task 1.

- [ ] **Step 1: Close descendants in `closeTabs`**

Expand the id set before the loop: `for (const t of openTabs) if (t.parentId && ids.has(t.parentId)) all.add(t.id)` (children only nest one level). The rest of the function keeps working over `all`, including the active-tab fallback.

- [ ] **Step 2: Close the child with its preset**

In `deletePreset`, after `presetsApi.remove`, call `closeTab(childTabId(preset.requestId, preset.id))` and keep the existing `presetsByRequest` update.

- [ ] **Step 3: Prune and rename in `load()`**

Inside the `details.every(...)` block, build `childNames` from the loaded presets (`childTabId(p.requestId, p.id)` -> `p.name`) and replace the inline filter/map with `pruneTabs(prev, names, childNames, owners)`. When the `linked` tab is a child, only add it if its parent is in `kept` (add both otherwise).

- [ ] **Step 4: Type check**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: no output.

---

### Task 5: CHANGELOG

**Files:**
- Modify: `CHANGELOG.md`

- [ ] **Step 1: Add an `[Unreleased]` entry**

Under `### Added`: `**Apiker preset sub tabs**: clicking a preset opens it as a second-level tab under its request's tab instead of overwriting that tab's inputs; each preset tab keeps its own inputs, result and send state, the parent's inputs stay untouched, closing the parent closes its children, and the open preset tabs persist with the tab list.`

---

### Task 6: End-to-end verification

**Files:**
- Modify: `docs/superpowers/specs/2026-12-07-apiker-preset-subtabs-design.md` (fill `Results`)

- [ ] **Step 1: Static checks**

Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Run: `pnpm --filter eling-dashboard exec eslint src/app/dashboard/apiker`
Expected: no output / no errors.

- [ ] **Step 2: Playwright on `POST /api/judge/test`**

In the running dashboard at 1920x1080: create two presets with distinct bodies (`probe-sub-1` -> `{"probe":"S1"}`, `probe-sub-2` -> `{"probe":"S2"}`), open both as sub tabs from the tree, and check: each pill shows its own body; the `Request` pill still shows the parent's body; reload restores both sub tabs and the active pill; closing the parent closes both; deleting a preset closes its pill. Repeat once for a Scratchpad entry preset: no environment selector, and Send addresses the entry, not a module. Then delete the probe presets and restore the request body.

- [ ] **Step 3: Update the spec's Results**

Record test counts, browser findings, and any deviation in the spec's `Results` section.

- [ ] **Step 4: Commit (only after the user's go-ahead)**

Take `commit_lease` (`ttl_seconds` 900), stage only the files of this feature by explicit path, commit as one frontend change, then `commit_release`. Do not commit until the user approves.
