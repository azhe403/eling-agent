# Apiker Module Header Builder Design Specification

- **Date:** 2026-12-05
- **Status:** Approved (2026-12-05)
- **Target Projects:** `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-11-30-apiker-design.md`; this changes only the dashboard editor for `ApikerModule.headers`.

---

## 1. Overview & Scope

Replace the raw `Name: value` textarea in a module's Headers settings with a row builder: one name input, one value input, and a remove control per stored header, plus an Add header button. The section still sends `ApikerHeader[]` through `PUT /api/apiker/modules/{id}`.

Amendment 2026-12-05 (see `docs/superpowers/specs/2026-12-05-apiker-header-enable-disable-design.md`): rows also carry an `enabled` checkbox; `ApikerHeader` gains `enabled` (default `true`), persisted and on the wire, disabled headers are not sent and do not shadow inherited ones; backend `ApikerRequestResolver` filters them, and `PUT /api/apiker/modules/{id}` preserves `enabled`. No data migration.

The inherited-headers panel remains read-only and keeps its current grouping, replacement marks, and explanatory text.

### 1.1 In scope

- A stored header is edited as two fields (`name`, `value`) rather than one raw line.
- Rows can be appended and removed.
- Existing stored headers load as rows; an empty module starts with no rows and an Add button.
- The existing dirty tracking, error display, Save button, and remount after save stay in place.
- Manual input validation keeps the server contract: a name is required and a value may contain colons.

### 1.2 Out of scope

- Environment default headers keep their current form; this change is only for module headers.
- No raw/JSON mode switch, drag reordering, or bulk paste.
- No change to inherited-header calculation or the executor's header precedence (except the `enabled` filter added by the 2026-12-05 amendment above).

---

## 2. Approaches considered

1. **Row builder (selected).** Each header is a pair of shadcn `Input` fields with remove and Add controls. This directly matches the requested "builder" interaction, makes adding and removing explicit, and cannot produce malformed `Name: value` lines.
2. **Textarea with insert/delete helpers.** Buttons could add or remove lines while keeping the raw editor. This is smaller, but it keeps the raw format the user asked to replace and leaves colon parsing as a possible source of errors.

The row builder is the only option that satisfies the request and keeps validation local to the form.

---

## 3. Design

`ModuleHeaders` keeps `ApikerHeader[]` as its draft state instead of a `string`. It initializes the draft from `module.headers`, reports dirty state by comparing the draft with the stored headers, and calls `apikerApi.updateModule(..., headers)` on Save.

Each row uses stable local keys so removing a middle row does not scramble input focus. Empty rows are not silently sent: saving validates that every name is non-empty, and blank untouched rows are omitted. The inherited panel is unchanged.

---

## 4. Verification

- Unit tests for any extracted header draft helpers (normalization, colon-safe values, dirty comparison).
- `tsc --noEmit` and `eslint` for the changed frontend files.
- Browser check at a wide viewport: open a module's Headers section, add a header, edit and remove one, save, reload, and confirm the stored rows and inherited panel still render correctly.
