# Apiker Swagger 2.0 Import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apiker imports Swagger 2.0 JSON documents into request drafts instead of refusing them.

**Architecture:** `ApikerOpenApiImporter` accepts `swagger: "2.0"` next to `openapi: 3.x` and branches only where the shapes differ: body examples come from `parameters` with `in: body`, and `ApikerEndpoints.Seed` builds a default environment from `schemes[0]` + `host` + `basePath` when there is no `servers`.

**Tech Stack:** .NET 10, C# records with source-generated JSON, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-07-apiker-swagger2-import-design.md`

## Global Constraints

- OpenAPI 3.x behavior stays byte-identical; only the version gate, path-level parameters and the 2.0 body branch change.
- Internal `$ref` values stay raw; no external fetch; 4 MB cap unchanged.
- Every catch logs; commit messages are one short conventional line.
- Run only the changed test layers: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker` and the `Eling.Backend.Tests` equivalent.
- Always add a `CHANGELOG.md` entry. Do not commit without the user's go-ahead; when committing, take the Eling commit lease first and stage only task-owned files.

## Review Focus

1. A 2.0 document with `schemes: ["https"]`, `host` and `basePath` - the seeded environment must be `https://host/basePath`, default, exactly one.
2. A 2.0 body parameter carrying only `schema.example` - the step body must be that JSON, serialized.
3. Both path-level and operation-level query parameters - each placeholder appears once, no duplicates.
4. `swagger: "1.2"` - still refused with `unsupported_version`, and the refresh flow keeps existing data.
5. A 2.0 document with no `host` - no environment is seeded, and the import still succeeds.

---

### Task 1: Accept Swagger 2.0 in the importer

**Files:**
- Modify: `src/backend/Eling.Core/Apiker/ApikerOpenApiImporter.cs`
- Test: `tests/Eling.Core.Tests/Apiker/ApikerOpenApiImporterTests.cs`

**Interfaces:**
- Produces: `Import(string json, ILogger? logger = null)` accepts `swagger: "2.0"`; `PathWithQuery(string path, JsonObject pathItem, JsonObject operation)`; `ExampleBody(JsonObject operation)` returns the 2.0 body example.

- [ ] **Step 1: Write the failing tests**

```csharp
private const string Swagger20 = """
{
  "swagger": "2.0",
  "info": { "title": "Legacy", "version": "1.0" },
  "host": "api.example.com",
  "basePath": "/v1",
  "schemes": ["https"],
  "tags": [{ "name": "Orders" }],
  "paths": {
    "/orders": {
      "parameters": [{ "name": "tenant", "in": "query" }],
      "get": { "operationId": "listOrders", "tags": ["Orders"], "parameters": [{ "name": "page", "in": "query" }] },
      "post": { "operationId": "createOrder", "parameters": [
        { "name": "body", "in": "body", "schema": { "example": { "a": 1 } } }
      ] }
    }
  }
}
""";

[Fact]
public void Swagger20_ProjectsOperations()
{
    var result = ApikerOpenApiImporter.Import(Swagger20);

    Assert.Equal("Legacy", result.Title);
    Assert.Equal(2, result.Requests.Count);
    Assert.All(result.Requests, r => Assert.Equal("Orders", r.Folder));
}

[Fact]
public void Swagger20_PathAndOperationQueryParameters_BecomePlaceholders()
{
    var result = ApikerOpenApiImporter.Import(Swagger20);

    Assert.Equal("/orders?tenant={{tenant}}&page={{page}}",
        Assert.Single(result.Requests, r => r.Name == "listOrders").Step.PathOrUrl);
}

[Fact]
public void Swagger20_BodyParameterExample_SeedsStepBody()
{
    var result = ApikerOpenApiImporter.Import(Swagger20);

    Assert.Equal("{\"a\":1}", Assert.Single(result.Requests, r => r.Name == "createOrder").Step.Body);
}

[Fact]
public void Swagger20_XExample_WinsOverSchemaExample()
{
    const string spec = """
    { "swagger": "2.0", "paths": { "/x": { "post": { "parameters": [
      { "name": "body", "in": "body", "x-example": "{\"b\":2}", "schema": { "example": { "a": 1 } } }
    ] } } } }
    """;

    var result = ApikerOpenApiImporter.Import(spec);

    Assert.Equal("{\"b\":2}", Assert.Single(result.Requests).Step.Body);
}

[Fact]
public void Swagger12_ThrowsUnsupportedVersion()
{
    var ex = Assert.Throws<InvalidOperationException>(() => ApikerOpenApiImporter.Import("{\"swagger\":\"1.2\"}"));

    Assert.Contains("unsupported_version", ex.Message);
    Assert.Contains("1.2", ex.Message);
}
```

Also change the existing `SwaggerDocument_ThrowsUnsupportedVersion` fixture from `{"swagger":"2.0"}` to `{"swagger":"1.2"}` (2.0 is now valid) and rename it `Swagger12Document_ThrowsUnsupportedVersion`.

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~ApikerOpenApiImporterTests`
Expected: FAIL - 2.0 documents are refused with `unsupported_version`.

- [ ] **Step 3: Implement the version gate, merged parameters and the 2.0 body**

In `Import`: read `root["swagger"]` as a string; when present it must be `"2.0"`, otherwise `Failure("unsupported_version", $"Swagger {value} documents are not supported")`; when absent keep the existing `openapi` 3.x check.

In `PathWithQuery(string path, JsonObject pathItem, JsonObject operation)`: collect the `query` names from `pathItem["parameters"]` first, then `operation["parameters"]`, skipping names already added, and build the same `name={{name}}` string. The call site passes `pathItem`.

In `ExampleBody`: keep the `requestBody` branch; when the operation has `parameters`, take the first entry with `in == "body"`: return `x-example` verbatim when it is a string, else `schema.example?.ToJsonString()`; null when neither.

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS.

---

### Task 2: Seed the environment from host, basePath and schemes

**Files:**
- Modify: `src/backend/Eling.Backend/Apiker/ApikerEndpoints.cs` (`Seed`)
- Test: `tests/Eling.Backend.Tests/Apiker/ApikerEndpointsTests.cs`
- Test: `tests/Eling.Backend.Tests/Apiker/ApikerImportServiceTests.cs` (fixture update only)

**Interfaces:**
- Consumes: the 2.0 acceptance from Task 1.
- Produces: `Seed(json, moduleId, now)` returns one default environment `env-1` with `schemes[0]://host/basePath` when a 2.0 document has `host` and no usable `servers`.

- [ ] **Step 1: Write the failing test**

In `ApikerEndpointsTests`, modeled on `ImportOpenApi_File_CreatesSpecAndRequest`:

```csharp
[Fact]
public async Task ImportOpenApi_Swagger20_SeedsEnvironmentFromHost()
{
    var module = await CreateModule("LegacyModule", null);
    const string json = """
        {
          "swagger": "2.0",
          "info": { "title": "Legacy", "version": "1.0" },
          "host": "api.example.com",
          "basePath": "/v1",
          "schemes": ["https"],
          "paths": { "/ping": { "get": { "operationId": "legacyPing" } } }
        }
        """;
    using var form = new MultipartFormDataContent();
    form.Add(new StringContent("legacy-spec"), "name");
    var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
    file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
    form.Add(file, "file", "swagger.json");

    var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var envs = await _client.GetFromJsonAsync<List<ApikerEnvironment>>($"/api/apiker/modules/{module.Id}/environments", WebJson);
    var env = Assert.Single(envs!);
    Assert.Equal("https://api.example.com/v1", env.BaseUrl);
    Assert.True(env.IsDefault);
}
```

And a document without `host` still imports and seeds nothing:

```csharp
[Fact]
public async Task ImportOpenApi_Swagger20WithoutHost_SeedsNoEnvironment()
{
    var module = await CreateModule("LegacyNoHost", null);
    const string json = """{ "swagger": "2.0", "paths": { "/ping": { "get": { "operationId": "ping" } } } }""";
    using var form = new MultipartFormDataContent();
    form.Add(new StringContent("no-host-spec"), "name");
    var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
    file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
    form.Add(file, "file", "swagger.json");

    var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var envs = await _client.GetFromJsonAsync<List<ApikerEnvironment>>($"/api/apiker/modules/{module.Id}/environments", WebJson);
    Assert.Empty(envs!);
}
```

Also change `ApikerImportServiceTests.Refresh_DocumentNotOpenApi_KeepsDataAndRecordsReason` to fetch `{ "swagger": "1.2" }` (2.0 is now valid), keeping its assertions.

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
Expected: FAIL - no environment is seeded for a 2.0 document.

- [ ] **Step 3: Implement the 2.0 branch in `Seed`**

After the `servers` loop yields nothing, and only when `root["host"]` is a non-blank string: take `schemes[0]` when it is `http`/`https` (else `http`), `basePath` when it starts with `/` (trim trailing `/`), build `scheme://host + basePath`, validate with `Uri.TryCreate(..., UriKind.Absolute, ...)`, and add one `ApikerEnvironment` named `env-1`, default, empty headers.

- [ ] **Step 4: Run the tests to verify they pass**

Run: same filter as Step 2.
Expected: PASS.

---

### Task 3: CHANGELOG

**Files:**
- Modify: `CHANGELOG.md`

- [ ] **Step 1: Add an `[Unreleased]` entry**

Under `### Added`: `**Apiker imports Swagger 2.0 JSON**: \`ApikerOpenApiImporter\` accepts \`swagger: "2.0"\` documents (other Swagger versions are still refused with \`unsupported_version\`), reads query placeholders from path-level and operation-level parameters, seeds the step body from an \`in: body\` parameter (\`x-example\`, else \`schema.example\`), and the import seeds a default environment from \`schemes\` + \`host\` + \`basePath\` when the document has no \`servers\`.`

---

### Task 4: Verification

- [ ] **Step 1: Run both layers**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker`
Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
Expected: all green.

- [ ] **Step 2: Update the spec's Results**

Fill `Results` in `docs/superpowers/specs/2026-12-07-apiker-swagger2-import-design.md` with the test counts and any deviation.
