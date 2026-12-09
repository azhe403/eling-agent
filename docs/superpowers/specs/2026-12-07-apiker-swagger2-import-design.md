# Apiker Swagger 2.0 Import Design Specification

- **Date:** 2026-12-07
- **Status:** Draft (waiting for approval)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`
- **Extends:** `docs/superpowers/specs/2026-11-30-apiker-design.md` (import rules) - this lifts its "OpenAPI 3.x JSON only" constraint for Swagger 2.0 JSON.

---

## 1. Overview & Scope

Importing a Swagger 2.0 document fails with `unsupported_version: Swagger 2.0 documents
are not supported` (`ApikerOpenApiImporter.Import`). Swagger 2.0 is structurally close to
OpenAPI 3.x for the parts Apiker projects - `paths` × method, `tags` for folders, query
parameters with the same `in: query` shape - so the importer accepts it and branches only where
the shapes differ: the request body lives in `parameters` with `in: body` instead of
`requestBody`, and the base URL comes from `host` + `basePath` + `schemes` instead of `servers`.

### 1.1 In scope

- `ApikerOpenApiImporter` accepts `swagger: "2.0"`; any other `swagger` version is still refused
  with `unsupported_version` naming the version found, and a document with neither field keeps
  `not_openapi_document`.
- Query parameters keep working unchanged (`in: query` is the same shape), and path-level
  `parameters` are now merged with the operation's, for both versions.
- The body example for 2.0 comes from the `in: body` parameter: `x-example`, else
  `schema.example`, else none.
- `ApikerEndpoints.Seed` also seeds one default environment from `schemes[0]` (default `http`) +
  `host` + `basePath` when a 2.0 document has no `servers`, keeping the existing `servers` rule
  for 3.x.
- Tests: Core importer tests for a 2.0 fixture (operations, query placeholder, body example,
  tag folder, duplicate names), a 1.2 refusal and the missing-version case; Backend endpoint
  tests replace the 2.0-refusal case with a 2.0 import that creates requests and one seeded
  environment.

### 1.2 Out of scope

- Swagger 2.0 YAML; the Apiker import reads JSON only, as it does for 3.x.
- `formData` bodies, `consumes`/`produces` media types, and external `$ref` fetching;
  internal `$ref` values stay raw as they already do for 3.x.
- The OpenAPI reader behind the network tools (`openapi_list`, `openapi_operation`), which
  keeps refusing 2.0.
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **Direct 2.0 projection. (Selected.)** Accept both versions in the importer and branch on the
   two shapes that differ (body example, base URL seeding). Smallest change; reuses the whole
   path/method/tag loop.
2. **Normalize 2.0 into a 3.x-shaped document first** (`definitions` → `components/schemas`,
   body parameters → `requestBody`, `host`/`basePath` → `servers`), then reuse the importer as
   is. More complete but more code and edge cases for data the importer mostly ignores.
3. **Keep refusing and only improve the message** with a conversion hint. No import happens, so
   it does not solve the actual need.

---

## 3. Design

`Import` reads the version first: a `swagger` field is accepted when it equals `2.0`, otherwise
`unsupported_version`; a document with neither field stays `not_openapi_document`. Everything
after the version check is shared.

`PathWithQuery(path, pathItem, operation)` concatenates the path-level and operation-level
parameter arrays before collecting `in: query` names, so 2.0 documents that declare shared
parameters on the path item produce their placeholders too (3.x benefits from the same rule).

`ExampleBody` keeps the 3.x branch and adds the 2.0 branch: the first `in: body` parameter,
`x-example` as a JSON string when present, else `schema.example` serialized.

`Seed(json, moduleId, now)`: when `servers` yields nothing and the document has `host`, one
environment is created from `schemes[0]` (only `http`/`https`, default `http`) + `host` +
`basePath` (default empty), named `env-1` and marked default - the same shape as a seeded
`servers` environment.

---

## 4. Verification

- `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerOpenApiImporterTests`
  and the `ApikerEndpointsTests` filter in `Eling.Backend.Tests`.
- One browser import of a real Swagger 2.0 JSON through the Apiker import dialog, when a
  browser tool is available.

### Results (2026-12-07)

- Core: `ApikerOpenApiImporterTests` 19/19; the whole Apiker filter 69/69.
- Backend: `ApikerEndpointsTests` + `ApikerImportServiceTests` 41/41; the whole Apiker filter 82/82.
- The 2.0 fixture projects two operations into the Orders folder, merges path-level and operation-level query placeholders into `/orders?tenant={{tenant}}&page={{page}}`, seeds the body from `schema.example`, and uses a string `x-example` verbatim.
- Environment seeding: a 2.0 document with `host`/`basePath`/`schemes` seeds one default `env-1` (`https://api.example.com/v1`); without `host` the import still succeeds and seeds nothing.
- The refresh test that used `{ "swagger": "2.0" }` as an unsupported document now uses `{ "swagger": "1.2" }`, since 2.0 is valid.
- No browser check: no browser tool was available in this session at verification time.
