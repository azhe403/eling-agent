# Apiker Editable Stored Path Design Specification

- **Date:** 2026-12-10
- **Status:** Implemented (2026-12-10, user-approved scope)
- **Target Projects:** `Eling.Backend`, `tests/Eling.Backend.Tests`, `src/frontend/Eling.Dashboard`
- **Extends:** the Apiker spec binding (`ApikerImportService.Merge` regenerates every
  `Source == "openapi"` request on reimport and never touches manual ones) and the
  Postman import's path-only storage.

---

## 1. Intent

A request imported from a spec carries its stored path verbatim and there was no way to
change it afterwards: the panel only displayed the effective URL and the API had no
edit route, so a leftover segment such as `{{baseUrl}}` (from a Postman collection
imported before path-only storage) could neither be removed by hand nor survive a
reimport. The user asked for spec items that cannot refresh themselves to be editable.

## 2. Approaches considered

1. **File-sourced and manual items editable in place. (Selected, user decision.)**
   Manual requests (`Source != "openapi"`), Playground entries, and requests generated
   from a `file`-kind spec source may replace their stored path. A URL-sourced spec
   refreshes on a schedule (and on manual reimport), which would silently overwrite a
   hand edit, so its items stay locked to the document. Reimporting a spec file is a
   deliberate act and resets the edit; the request id survives the merge, so presets
   keyed by request id are unaffected either way.
2. **Every item editable, editing detaches it from the spec.** Most flexible, but an
   item silently stops following its spec the first time it is touched, and the next
   reimport spawns a fresh generated sibling.
3. **Only manual/Playground items editable.** The already-sanctioned Duplicate flow
   covers preservation, but the items that actually carry the unwanted variable stay
   uneditable.

## 3. Behavior

- `PUT /api/apiker/requests/{id}/path` with `{ "pathOrUrl": "..." }` replaces the first
  step's path for module requests; `PUT /api/apiker/scratchpad/{id}/path` does the same
  for Playground entries. Unknown id -> 404, blank path -> 400, URL-sourced generated
  request -> 400. Method, headers and body are untouched; `UpdatedAt` advances.
- The server decides editability from the request's own spec source
  (`SpecSourceId` -> `Kind == "file"`), never from the request alone.
- Dashboard: `RequestPanel` shows a mono input seeded with the stored path plus a
  Save button (Enter also saves; the form's submit stays Send) only when the item is
  editable; locked items keep the read-only effective-URL display. The panel follows
  path changes from reimports or other hosts by re-seeding its draft.
- Editable check on the client mirrors the server: `source !== "openapi"` or the
  module's bound spec is `kind == "file"`; Playground entries are always editable.

## 4. Verification

- `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~Apiker` -> 101/101,
  including `UpdatePath_FileSpecRequest_PersistsAndKeepsPresets` (file import, preset
  created, path edited, persisted on the module detail, preset still listed),
  `UpdatePath_UrlSpecRequest_IsRefused` (binding flipped to `url` in the store),
  `UpdatePath_CopyRequest_Succeeds_BlankAndUnknownRefused`, and
  `UpdateScratchPath_Persists`.
- Dashboard: `tsc --noEmit` and `eslint` clean on the touched files (the
  set-state-in-effect lint rule rejected an effect-based draft sync; the panel uses
  render-time adjustment instead); Apiker vitest suite 59/59.
- No browser check: no browser tool was available in this session at verification time.
  The editable input is visible only for the scopes above; a manual dashboard check on
  a file-imported module (edit the path, reload, confirm it stuck) is the remaining
  end-to-end confirmation.
