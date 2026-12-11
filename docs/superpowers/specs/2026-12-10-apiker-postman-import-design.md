# Apiker Postman Collection Import Design Specification

- **Date:** 2026-12-10
- **Status:** Draft (waiting for approval)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`
- **Extends:** the Apiker spec import (`ApikerOpenApiImporter`, `ApikerImportService`); this adds Postman Collection v2.x as a second accepted document format.

---

## 1. Overview & Scope

Importing a Postman Collection JSON fails with `not_openapi_document: the document has no
OpenAPI 3.x version field`, because Apiker only reads OpenAPI/Swagger documents. A small
dispatcher recognises a Postman collection by its `info.schema` marker and projects it with a
dedicated importer, so the same file can be imported into a module and reimported later.

### 1.1 In scope

- `ApikerSpecImporter.Import(json, logger?)` dispatches: a root object whose `info.schema`
  contains `getpostman.com` goes to the Postman importer, everything else keeps the existing
  OpenAPI path. `ApikerImportService.Bind`/`RefreshAsync` call the dispatcher instead of the
  OpenAPI importer directly.
- `ApikerPostmanImporter` walks `item[]` recursively: an item with a nested `item` is a folder,
  an item with `request` is one draft. The folder path is the nested item names joined with `/`.
- Per draft: `Name` from `item.name` (unique, case-insensitive, `-2`, `-3` suffixes);
  `OperationId` from `<folder>/<name>` (or the name at the root), so reimports match by identity
  even when two folders reuse a name; method from `request.method` (default `GET`).
- URL: only the relative path and query are stored, like an OpenAPI import: `url.raw` (or the
  assembled `path` plus enabled `query` entries) is reduced to its path by dropping scheme and
  authority and any leading `{{variable}}` segments (a `{{baseUrl}}` prefix is the base in
  disguise); later `{{variable}}` placeholders stay verbatim for the panel to fill in. A run
  completes the path with the environment's base URL. (Amended 2026-12-10, user request.)
- Headers: enabled `request.header` entries become `ApikerHeader` values on the step.
- Body by `body.mode`: `raw` is copied verbatim; `urlencoded` becomes `k=v&k2=v2`; `formdata`,
  `file` and `graphql` have no faithful HTTP-body equivalent here and leave the body empty (the
  request still imports).
- The collection name is the result title; the version is null. Auth, scripts and variables
  sections are ignored. The 4 MB cap, indented JSON payload storage and the reimport path are
  shared with OpenAPI imports.
- Tests: Core importer cases (folders, method/url/body/headers, url object, urlencoded, formdata
  skipped, duplicate names, empty collection, oversized, invalid JSON) plus a dispatcher case for
  each format; Backend endpoint test importing a Postman collection from a file.

### 1.2 Out of scope

- Postman Collection v1 and the Postman environment files.
- Auth, pre-request/test scripts, variables resolution and multipart file bodies.
- The OpenAPI reader behind the network tool group (`ImportedSpecStore`).
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **A dispatcher plus a dedicated Postman importer. (Selected.)** Each document format keeps
   its own parser and tests; the OpenAPI importer stays untouched, and the marker makes the
   choice explicit instead of guessed from the shape.
2. **Teach `ApikerOpenApiImporter` to read Postman too.** One entry point, but the class grows a
   second grammar and its name lies.
3. **One-off conversion of the user's file to OpenAPI.** Nothing reusable, and the collection
   loses fidelity on every import.

---

## 3. Design

`ApikerSpecImporter` parses only enough to read `info.schema` (`JsonDocument`), then delegates.
`ApikerPostmanImporter` mirrors the OpenAPI importer's shape: a 4 MB cap, `JsonNode` parsing,
`Failure(code, message)` exceptions for `invalid_spec`/`spec_too_large`, one `Unique` name set,
and an `ILogger?` parameter. Folders recurse with a prefix string. No external fetch, no execution.

---

## 4. Verification

- `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker`
- `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
- One dashboard import of the user's collection when a browser tool is available.

### Results (2026-12-10)

- Core: `ApikerPostmanImporterTests` 9/9 - folders and folder paths, mapped method/url/headers/body, a disabled header skipped, the URL assembled from host/path/query parts, duplicate leaf names suffixed with distinct operation ids, `formdata` leaving the body empty, a missing `item` as `invalid_spec`, an empty item array and the 4 MB cap; `ApikerSpecImporterTests` 3/3 - Postman routed by its marker, OpenAPI unchanged, malformed JSON still reported by the OpenAPI importer. The whole Apiker filter is 86/86.
- Backend: `ImportPostman_File_CreatesSpecAndRequests` imports a collection from a file - one request named `Upload` in folder `Files`, `OperationCount` 1. The whole Apiker filter is 95/95.
- No browser check: no browser tool was available in this session at verification time.
- Final review (2026-12-10, fresh reviewer): two Important findings fixed. Operation ids are now derived from the original item name with their own uniqueness set, so adding items elsewhere never renames an existing request (which could have lost it and orphaned its presets on reimport); two new tests pin stability and same-folder duplicates. The dashboard copy in `ModuleSource.tsx` now names OpenAPI 3.x, Swagger 2.0 and Postman Collection v2.x and the button reads `Import spec`. After the fixes: Core Apiker 88/88, Backend Apiker 95/95, dashboard `tsc`/`eslint` clean. Deferred minors are in the task ledger: object URLs lose port/hash, a string-valued `request` is skipped, missing tests for `urlencoded` and direct malformed JSON, `Source` still says `openapi`, stale OpenAPI-only wording in shared types and the route name, and duplicated importer boilerplate.
- Path-only storage (2026-12-10, user request from a dashboard screenshot showing `http://dev-bbcore-.../{{baseUrl}}/` stored verbatim): Postman imports now keep only the relative path and query. Scheme and authority are dropped (the environment base URL supplies them at run time, matching OpenAPI imports), and leading `{{variable}}` path segments such as `{{baseUrl}}` are dropped; later variables stay as panel placeholders. Pinned by `RawUrl_WithHostAndPort_KeepsOnlyPathAndQuery`, `LeadingBaseUrlVariable_IsDropped_LaterVariablesStay` (the screenshot shape becomes `/`) and `UrlObject_LeadingVariableSegment_IsDropped`; importer tests 14/14, Core Apiker filter 91/91, Backend Apiker filter 97/97. Dropping the port is now by design; an object URL's `hash` is still ignored. Already-imported requests take the new shape on their next reimport.
