# Apiker Postman Collection Import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apiker imports Postman Collection v2.x JSON documents into request drafts.

**Architecture:** A new `ApikerPostmanImporter` in `Eling.Core/Apiker` projects the collection tree, and `ApikerSpecImporter` dispatches by the `info.schema` marker so `ApikerImportService` keeps one entry point for Bind and Refresh.

**Tech Stack:** .NET 10, C#, System.Text.Json.Nodes, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-10-apiker-postman-import-design.md`

## Global Constraints

- The 4 MB cap, internal `{{variable}}` placeholders staying verbatim, and the indented JSON payload storage are shared with OpenAPI imports.
- No external fetch, no script execution; auth and scripts are ignored.
- Every catch logs or returns a coded failure; no tuple types.
- Run only the changed layers: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker` and the `Eling.Backend.Tests` equivalent.
- Always add a `CHANGELOG.md` entry. Do not commit without the user's go-ahead; when committing, take the Eling commit lease first and stage only task-owned files.

## Review Focus

1. A header with `disabled: true` - it must not reach the step.
2. `url` given as an object with array `host`/`path` and a query entry - the assembled URL keeps `{{variables}}` verbatim.
3. Two leaf items with the same name in different folders - names get `-2`, and their `OperationId`s stay distinct so a reimport cannot merge them.
4. `formdata` body mode - the request still imports with an empty body.
5. A collection whose `item` is missing or empty - a coded `invalid_spec` (missing) or an empty request list (empty array).

---

### Task 1: The Postman importer

**Files:**
- Create: `src/backend/Eling.Core/Apiker/ApikerPostmanImporter.cs`
- Test: `tests/Eling.Core.Tests/Apiker/ApikerPostmanImporterTests.cs`

**Interfaces:**
- Consumes: `ApikerHttpStep`, `ApikerHeader`, `ApikerImportedRequest`, `ApikerImportResult`.
- Produces: `public static ApikerImportResult Import(string json, ILogger? logger = null)` with the same failure codes as the OpenAPI importer (`invalid_spec`, `spec_too_large`).

- [ ] **Step 1: Write the failing tests**

A fixture collection with `info.schema` containing `getpostman.com`, a folder `Users` holding `Get user` (GET, url object with host array, path array, query `verbose={{v}}`, one enabled header and one disabled) and a nested folder `Admin/Stats` holding `Summary` (POST, raw body), plus a root-level `Health` (string url) and a `Multipart` item with a `formdata` body. Cases:

```csharp
Collection_ProjectsEveryLeaf_WithFolderPaths      // 4 requests; folders "Users", "Users/Admin/Stats", null
Request_MethodUrlHeadersBody_AreMapped             // GET, "http://api.example.com/users/{{id}}?verbose={{v}}", one header, raw body
DisabledHeader_IsSkipped
UrlObject_AssemblesFromParts                      // host array joined with ".", path array with "/"
DuplicateLeafNames_GetSuffixes_AndDistinctOperationIds
FormDataBody_LeavesBodyEmpty
MissingItem_ThrowsInvalidSpec                     // "invalid_spec"
EmptyItemArray_ProducesNoRequests
OverFourMegabytes_ThrowsSpecTooLarge
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerPostmanImporterTests`
Expected: FAIL - the type does not exist.

- [ ] **Step 3: Implement the importer**

Mirror `ApikerOpenApiImporter`: size cap, `JsonNode` parse, `Failure(code, message)`, `Unique(names, candidate)`, and a logger for the catch. Walk `item[]` recursively carrying the folder path; a leaf's `OperationId` is the folder path plus its unique name, its `Folder` is the folder path. Map `request.method` (upper, default GET), the URL (string verbatim, or object: `raw`; else `protocol` (default `http`) + `://` + `host` (array joined with `.`) + `/` + `path` (array joined with `/`) + enabled `query` pairs), enabled headers, and the body (`raw` verbatim, `urlencoded` joined as `k=v&...`, anything else null).

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS.

---

### Task 2: The dispatcher

**Files:**
- Create: `src/backend/Eling.Core/Apiker/ApikerSpecImporter.cs`
- Modify: `src/backend/Eling.Backend/Apiker/ApikerImportService.cs` (two call sites: `Bind`, `RefreshAsync`)
- Test: `tests/Eling.Core.Tests/Apiker/ApikerSpecImporterTests.cs`

**Interfaces:**
- Consumes: `ApikerPostmanImporter.Import`, `ApikerOpenApiImporter.Import`.
- Produces: `public static ApikerImportResult Import(string json, ILogger? logger = null)` - Postman when the root `info.schema` string contains `getpostman.com` (case-insensitive), OpenAPI otherwise.

- [ ] **Step 1: Write the failing tests**

```csharp
PostmanDocument_RoutesToPostmanImporter   // info.schema getpostman.com + one item -> Title is info.name
OpenApiDocument_StillImports              // the existing 3.x fixture shape -> requests projected
MalformedJson_FallsToOpenApiImporter_WhichReportsInvalidSpec
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerSpecImporterTests`
Expected: FAIL - the type does not exist.

- [ ] **Step 3: Implement `ApikerSpecImporter` and switch the two call sites**

Parse only enough to read `info.schema` with `JsonDocument`; a `JsonException` returns `false` from the detector so the OpenAPI importer reports the parse error with its own code. Replace `ApikerOpenApiImporter.Import(json)` with `ApikerSpecImporter.Import(json)` in `ApikerImportService.Bind` and `RefreshAsync`.

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS.

---

### Task 3: The endpoint imports a collection

**Files:**
- Test: `tests/Eling.Backend.Tests/Apiker/ApikerEndpointsTests.cs`

- [ ] **Step 1: Write the failing test**

`ImportPostman_File_CreatesSpecAndRequests`, modeled on `ImportOpenApi_File_CreatesSpecAndRequest`: multipart file with a small collection (`info.schema` getpostman.com, one folder and one leaf), then assert `OK`, `OperationCount == 1` and the module's request name.

- [ ] **Step 2: Run the test to verify it fails**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~ImportPostman_File`
Expected: FAIL - the OpenAPI importer refuses the collection.

Hmm - it would already pass once Task 2 is in. Run it before Task 2 if strict RED is wanted; otherwise treat it as an integration check of Task 2. Ruling: run it after Task 2 as an integration proof, noting the RED came from the importer unit tests.

- [ ] **Step 3: Run it to verify it passes**

Run: same filter. Expected: PASS.

---

### Task 4: CHANGELOG

**Files:**
- Modify: `CHANGELOG.md`

- [ ] **Step 1: Add an `[Unreleased]` entry**

Under `### Added`: `**Apiker imports Postman collections**: a Postman Collection v2.x JSON file is recognised by its \`info.schema\` marker and projected into requests - nested items become folders, method/url/headers/body are mapped (\`raw\` verbatim, \`urlencoded\` joined, \`formdata\`/file/graphql left empty), names are made unique and operation ids stay stable across reimports. Auth, scripts and variables are ignored.`

---

### Task 5: Verification

- [ ] **Step 1: Run both layers**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker`
Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
Expected: all green.

- [ ] **Step 2: Update the spec's Results**

Fill `Results` in `docs/superpowers/specs/2026-12-10-apiker-postman-import-design.md` with the counts and any deviation.
