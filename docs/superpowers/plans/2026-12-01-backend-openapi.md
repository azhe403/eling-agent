# Backend OpenAPI Document Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Serve the Eling backend's OpenAPI document at `/openapi/v1.json`.

**Architecture:** Use the first-party generator, registered and mapped only in owner mode. Skip `ApiEnvelopeMiddleware` for paths under `/openapi` so the document is not wrapped.

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, `Microsoft.AspNetCore.OpenApi`, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-01-backend-openapi-design.md`

## Global Constraints

- Package: `Microsoft.AspNetCore.OpenApi` `10.0.15` (stay on major 10).
- No Scalar or Swagger UI, no response-schema work on existing endpoints.
- Owner mode only, in debug and release builds.
- Everything tracked is written in English.
- Do not stage or commit. The working tree holds unrelated uncommitted work, including in `HttpLoop.cs`; never revert, restage or reformat it.
- Do not stop a running backend. If its output files are locked, build to a separate output directory.

## Review Focus

- A peer (non-owner) instance: must not serve the document. It maps no dashboard routes today, and the registration stays behind the same `ownerMode` guard.
- An unknown path such as `/openapi/nope.json`: it bypasses the envelope and falls through to the existing SPA fallback. Accepted, no handling added.
- A route the generator cannot describe: the whole document would fail with a 500. The Task 1 test builds the real route table, so this fails the test.

---

### Task 1: Serve the OpenAPI document

**Files:**
- Modify: `src/backend/Eling.Backend/Eling.Backend.csproj` (package reference)
- Modify: `src/backend/Eling.Backend/Bootstrap/HttpLoop.cs` (`BuildWebApplication`)
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardRoutes.cs` (`Map`)
- Modify: `CHANGELOG.md` (one "Added" entry under an `[Unreleased] - 2026-12-01` heading)
- Create: `tests/Eling.Backend.Tests/OpenApiDocumentTests.cs`

**Interfaces:**
- Consumes: `HttpLoop.BuildWebApplication(AppServices shared, ProjectContext context, int dashboardPort, bool isDevMode, ILoggerFactory loggerFactory, bool ownerMode = true, bool enableUpdateCheck = false)`
- Produces: `GET /openapi/v1.json`

- [ ] **Step 1: Write the failing test**

Class `OpenApiDocumentTests`, in `[Collection(ElingDataDirCollection.Name)]`. Follow `HttpLoopConfigurationIsolationTests` for the temp directory, scope and context setup, and make sure all data stays inside the temp directory. Build with `dashboardPort: 0`, start the app, read an IPv4 base address from `IServerAddressesFeature`, then stop and dispose the app.

Test `OwnerApp_ServesUnwrappedOpenApiDocument`, for `GET /openapi/v1.json`:

```csharp
Assert.Equal(HttpStatusCode.OK, response.StatusCode);
Assert.StartsWith("3.", root.GetProperty("openapi").GetString());
Assert.True(root.GetProperty("paths").TryGetProperty("/api/health", out _));
Assert.False(root.TryGetProperty("code", out _));
```

In the same test, for `GET /api/health`:

```csharp
Assert.Equal("ok", health.GetProperty("code").GetString());
```

Also feed the document text to `ApikerOpenApiImporter.Import(json)` and assert `Assert.NotEmpty(result.Requests);` (check the property name on `ApikerImportResult`).

- [ ] **Step 2: Run it and confirm it fails**

Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~OpenApiDocumentTests`
Expected: FAIL, because the path is not mapped (the SPA fallback answers instead). A failure in host startup is not the expected red; fix the test setup first.

- [ ] **Step 3: Implement**

1. Add the package reference.
2. In `BuildWebApplication`, call `builder.Services.AddOpenApi();` inside an `ownerMode` guard before `builder.Build()`.
3. In `DashboardRoutes.Map`, replace the unconditional envelope registration with `app.UseWhen(context => !context.Request.Path.StartsWithSegments("/openapi"), branch => branch.UseMiddleware<ApiEnvelopeMiddleware>());`, keeping it first in the pipeline and updating its comment.
4. Call `app.MapOpenApi();` before `MapFallbackToFile`.

- [ ] **Step 4: Run the tests**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~OpenApiDocumentTests|FullyQualifiedName~ApiEnvelopeTests|FullyQualifiedName~HttpLoopConfigurationIsolationTests"`
Expected: all PASS, no new build warnings from the touched files. If the generator rejects a route, stop and report the route and error.

- [ ] **Step 5: Add the CHANGELOG entry and report**

Report the changed files, the test output, and the number of paths in the generated document. Do not commit.
