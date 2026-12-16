# Apiker form bodies - implementation plan

Date: 2026-12-15
Spec: `docs/superpowers/specs/2026-12-15-apiker-form-body-design.md`

Each layer is verified and committed on its own (isolated index, commit lease).
The pre-commit hook maps the layer to its tests, so the commands below are the
targeted subset to run by hand before committing.

## Layer 1 - Core model and persistence

Files:

- new `src/backend/Eling.Core/Apiker/ApikerBody.cs` (`ApikerBodyType`,
  `ApikerFormField`)
- `ApikerModels.cs`: `ApikerHttpStep` gains `BodyType` and `FormFields`
- `ApikerResolvedRequest.cs`: carries them
- `ApikerPresetValues.cs`, `ApikerPresetInputs.cs`: read/override them from the
  preset inputs JSON
- tests: new `tests/Eling.Core.Tests/Apiker/ApikerBodyTests.cs`,
  `ApikerPresetInputsTests.cs`

Verify: `dotnet test tests/Eling.Core.Tests --filter "FullyQualifiedName~ApikerBodyTests|FullyQualifiedName~ApikerPresetInputsTests"`

## Layer 2 - Core resolver, executor and curl

Files:

- `ApikerRequestResolver.cs`: effective type/fields, variable substitution
- `ApikerHttpExecutor.cs`: content per kind (form, multipart, file parts)
- `ApikerCurlBuilder.cs`: `-d` for urlencoded, `-F` for multipart
- `ApikerCurlParser.cs`: `-d/--data*`, `--data-urlencode`, `-F/--form`
- tests: `ApikerResolverTests.cs`, `ApikerHttpExecutorTests.cs`,
  `ApikerCurlBuilderTests.cs`, `ApikerCurlParserTests.cs`

Verify: `dotnet test tests/Eling.Core.Tests --filter "FullyQualifiedName~ApikerResolverTests|FullyQualifiedName~ApikerHttpExecutorTests|FullyQualifiedName~ApikerCurlBuilderTests|FullyQualifiedName~ApikerCurlParserTests"`

## Layer 3 - Backend run path and MCP

Files:

- `ApikerDtos.cs`: `ApikerRunRequest` gains `BodyType`, `FormFields`
- `ApikerEndpoints.cs`: run and curl preview pass them
- `ApikerRunPreset.cs`: preset values carry them
- `Mcp/Tools/ApikerRunTool.cs`: `bodyType` and `formFields` parameters
- tests: `tests/Eling.Backend.Tests/Apiker/ApikerToolsTests.cs` (or the
  existing run-tool test file)

Verify: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~Apiker"`

## Layer 4 - Dashboard

Files:

- `apiker-client.ts`: form field and body type types; run/preview payloads
- `request-inputs.ts` (+ `request-inputs.test.ts`): inputs carry the type and
  rows, parse/serialize, `buildRun`
- `RequestPanel.tsx`: body type select and the field rows editor
- `Apiker.tsx`: seed the inputs from the stored step, read a preset's keys

Verify: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/apiker/request-inputs.test.ts`
then `pnpm --filter eling-dashboard exec tsc --noEmit`.

## Done

`pwsh scripts/clean-bin.ps1` and the final report (layer, hash, tests, what is
left).

## Result (2026-12-16)

Every layer landed: `454c056` (Core model + preset inputs), `6d3b7e0` (executor, resolver,
curl), `91abfd2` (run API + MCP), `60129fd` (dashboard editor). Core Apiker tests 125/125 and
dashboard Apiker tests 104/104 pass on the final tree. The backend Apiker suite passed 132/132
when it last ran; a later run was blocked by another session's unregistered web push service in
the test host, not by this work.
