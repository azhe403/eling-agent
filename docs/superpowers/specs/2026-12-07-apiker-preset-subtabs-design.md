# Apiker Preset Sub Tabs Design Specification

- **Date:** 2026-12-07
- **Status:** Draft (waiting for approval)
- **Target Projects:** `src/frontend/Eling.Dashboard`
- **Extends:** the Apiker presets feature (`presets.json`, `PresetList`, `PresetSaveControl`); this changes what clicking a preset does.

---

## 1. Overview & Scope

Today clicking a preset replaces the inputs of the parent request tab in place: the parent loses
whatever was typed, there is no way to tell which preset is applied, and two presets cannot be
compared. Presets now open as sub tabs of the tab of their request. The main tab strip stays as it
is; a request tab shows a second-level tab row with one entry per preset sub tab.

```
[ POST /api/judge/test ]                             <- main strip
  Request | Preset A | Preset B                      <- preset row, inside content
  ...the panel of the active preset...
```

### 1.1 In scope

- A sub tab is identified by `<parentId>::<presetId>` and named after the preset. Its inputs, send
  result and in-flight state live in the existing per-tab maps (`inputsByTab`, `resultByTab`,
  `sendingTabs`), so nothing is shared with the parent.
- The first pill of the preset row is `Request`: the parent's own inputs, with exactly the content
  the tab shows today.
- Clicking a preset in the tree list (module request or Scratchpad entry) opens its sub tab if
  needed and activates it. It never writes over the parent's inputs; `applyPreset` becomes
  `openPreset`.
- Sub tabs are editable and sendable like any tab. Their inputs are saved under the sub tab id in
  `inputs.json` and Send uses those values.
- Each pill has a close button. Closing the parent closes its children; deleting a preset closes its
  sub tabs.
- Open sub tabs and the active pill of each parent persist with the open tabs (`?tabs=` plus
  localStorage), so a reload restores the same view.
- `Create preset` snapshots the active sub tab's inputs when that request is the active tab,
  otherwise the request's own inputs: values just tuned in a sub tab are what the user means to
  save.

### 1.2 Out of scope

- Editing, renaming or updating a preset from its sub tab; the preset stays a snapshot.
- Backend endpoints; presets, inputs and runs already have their APIs.
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **Single strip, child tabs indented after their parent.** Compact and keeps parent-child order
   visible, but mixes two levels of navigation in one row and gets noisy with many presets.
2. **Second-level tab row inside the request tab content. (Selected.)** The main strip keeps one
   job, presets are scoped to the request in front of the user, and the nesting is unambiguous.
3. **Flat top-level tabs named `request · preset`.** Least code, but no grouping, and the strip
   fills up with near-duplicate tabs; rejected.

---

## 3. Design

`OpenTab` gains `parentId?: string` and `activeChild?: string`. Sub tabs are ordinary entries in
`openTabs` with `parentId` set; `EndpointTabList` renders only top-level entries, and the preset row
renders the children of the active tab. Because every map is already keyed by tab id, isolation,
persistence of inputs and per-tab sending come for free.

A new `PresetTabRow` component renders inside the `TabsContent` of a request or Scratchpad tab:
`Request` plus one pill per child, with close buttons. `RequestTree` and `ScratchpadTree` rename
their callback to `onOpenPreset`. `parseStoredTabs` validates the new fields and drops children
whose parent is absent.

---

## 4. Verification

- Playwright against `POST /api/judge/test` (the user's sample request), driving the real page:
  open two presets, confirm each keeps its own body, the parent keeps its own; reload restores the
  sub tabs and active pill; closing the parent closes the children; deleting a preset closes its
  sub tab.
- `pnpm --filter eling-dashboard exec tsc --noEmit` and `eslint` on changed files.

### Results (2026-12-07)

- Frontend: `tabs-state.test.ts` 7/7 (sub tab round-trip, orphan drop, stale `parentId` cleanup, same-name presets, `pruneTabs` rename/close cases); the whole Apiker folder 48/48; `tsc --noEmit` and `eslint` clean.
- Browser (Playwright, 1920x1080, `POST /api/judge/test`): opening two presets creates two sub tabs, each keeps its own body (A and B), and the `Request` pill shows the parent's body (P); switching pills switches the editor; a reload restores both pills and the active one; closing the parent tab closes the children and the active id falls back to an existing tab; deleting a preset closes its pill (the row disappears when it was the last child).
- Deviation: `PresetTabRow`'s prop is `subTabs`, not `children` - a prop named `children` of type `OpenTab[]` reads like React children.
- Follow-up (2026-12-07): the main strip now receives the root tab id as its active id (a sub tab is not rendered there), and `PresetTabRow` scrolls the active pill into view like `EndpointTabList` does. Verified at a 380 px viewport: with the row overflowing, activating the third pill moved `scrollLeft` to 74 and activating the first moved it back.
- Follow-up (2026-12-07): the active sub tab pill is marked exactly like the parent strip's active tab - a 2 px foreground bottom border and the muted background on the pill wrapper (measured with `getComputedStyle`: identical 2 px border colour and background on both the sub pill and the main tab); inactive pills stay muted with a transparent border.
- Final review (2026-12-07, fresh reviewer): two Important findings fixed - the pre-existing `tabs-state.test.ts` cases were restored next to the new ones, and closing the active preset pill now falls back to its parent request via the extracted, unit-tested `fallbackTabId` instead of an unrelated last tab. Deferred minors are recorded in the task ledger: duplicate parent append on a stale `?tab=` link, leave-flush not covering in-app navigation and the keepalive size cap, a grandchild edge in `parseStoredTabs`, the stale "Apply preset" tooltip, an orphan child when the preset's request is gone, a ref written inside a state updater, and per-parent active pill not remembered.
- The Scratchpad case was not re-run in the browser at the end (its entry sat in a collapsed folder); the code path is shared with module requests, a Scratchpad sub tab had already been created while probing, and the environment selector renders only when the tab has a module id.
