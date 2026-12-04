# Backend OpenAPI document

## Intent

The Eling backend exposes a large HTTP API with no machine-readable description. Publish an OpenAPI document so tools (Apiker, Apidog, Postman) can consume it.

## Goals

- Serve the document at `/openapi/v1.json` using `Microsoft.AspNetCore.OpenApi`.
- Serve it only on the instance that owns the dashboard (loopback listener), in both debug and release builds.

## Non-goals

- No browser UI (Scalar, Swagger UI).
- No completion of response schemas for untyped `Results.*` handlers.
- No description of the response envelope inside the schemas. Documented response schemas therefore show the unwrapped payload.

## Shell config schema failure and its fix

With the generator first installed, `/openapi/v1.json` answered 500 with a `System.Text.Json.JsonException` converting to `DateTimeOffset`.

Root cause (reproduced standalone on `Microsoft.AspNetCore.OpenApi` 10.0.15, and on unchanged copies of the shell types): for a constructor parameter `DateTimeOffset x = default`, reflection reports `HasDefaultValue = true` with `DefaultValue = null`, and the schema exporter serializes that null as a `DateTimeOffset`. `DateTime` and `Guid` fail the same way.

Applied fix: the `createdAt` and `updatedAt` date parameters of the shell types are `DateTimeOffset? = null`. The matching `ShellConfig.UpdatedAt` and `ShellRuleBase.CreatedAt` properties are nullable too, because a JSON constructor parameter must have the same type as its property (a nullable parameter alone throws `InvalidOperationException` on deserialization). The constructors still replace null or `default` with the current time. Observable difference: the document describes these two fields as nullable, and C# callers see nullable types. Both shell config routes are described; the earlier temporary `ExcludeFromDescription()` was removed.

Not used: `[Optional]` does not compile after parameters with defaults (CS1737). Moving the dates out of the constructors into `init` accessors also worked on copies, but the owner chose nullable.

## Constraint

`ApiEnvelopeMiddleware` wraps every JSON response in `{ code, message, data }`. A wrapped document is not valid OpenAPI, so requests under `/openapi` must bypass the envelope. All other paths keep the current behavior.

## Approaches

| Approach | Trade-off |
|---|---|
| Document only (chosen) | One first-party package; enough for tool consumption. |
| Document plus Scalar UI | Adds a third-party package and makes destructive and command-running endpoints clickable in a browser. |
| Hand-written spec file | No package, but drifts from the routes. |

## Verification

A test requests `/openapi/v1.json` from an in-process owner app and asserts that the root has a `3.x` `openapi` field, `paths` includes a known route, and there is no envelope. A second assertion confirms an ordinary API route is still wrapped.

## Verification results (2026-12-01)

- Shell tests, `OpenApiDocumentTests`, `ApiEnvelopeTests` and `HttpLoopConfigurationIsolationTests`: 204 passed, 0 failed. The OpenAPI test failed before the fix.
- Running dev backend: the document has 133 paths including `GET` and `PUT /api/shell/config`; `GET /api/shell/config` answers `ok` with the timestamp filled.
- The test confirms `ApikerOpenApiImporter` accepts the document. Import through the dashboard, saving through `PUT` on the live backend, and Native AOT publishing were not tried.
- Not committed at the time of writing.

## Left to the builder

Where the registration lives (service registration and route mapping), and the exact way the envelope is bypassed.
