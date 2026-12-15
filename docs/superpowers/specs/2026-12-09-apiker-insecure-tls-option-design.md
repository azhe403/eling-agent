# Apiker Insecure TLS Option Design Specification

- **Date:** 2026-12-09
- **Status:** Draft (waiting for approval)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `src/frontend/Eling.Dashboard`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`
- **Extends:** the Apiker environments and spec-source import (`ApikerEnvironment`, `ApikerSpecSource`, `ApikerHttpExecutor`, `ApikerImportService`); this adds an opt-out of TLS certificate validation, off by default.

---

## 1. Overview & Scope

Development endpoints (and spec URLs) often serve a self-signed certificate, and an Apiker run or
reimport against them fails certificate validation. Add a per-environment and per-spec-source
switch that skips certificate validation for exactly that traffic, off by default, so a dev
environment can talk to `https://localhost:5001` without weakening every other request.

### 1.1 In scope

- `ApikerEnvironment` gains `InsecureTls` (bool, default `false`) and `ApikerSpecSource` gains
  `InsecureTls` (bool, default `false`); stored JSON without the field reads `false`. No
  migration.
- `ApikerResolvedRequest` carries the resolved environment's flag, so the dashboard run endpoint
  and the `apiker_run` MCP tool send it to `ApikerHttpExecutor.SendAsync(..., bool insecureTls)`
  without a second lookup.
- `ApikerHttpExecutor` keeps a second shared `HttpClient` whose handler sets
  `ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator`
  (same `AllowAutoRedirect = false`); the call picks it only when asked. Redirect hops stay on
  the same client. Every insecure run logs one warning naming the host.
- `ApikerImportService.FetchAsync` accepts `insecureTls` and builds its client accordingly when
  none is supplied; `RefreshAsync` passes `spec.InsecureTls`. The import endpoint takes an
  `insecureTls` form field, stores it on the new spec source and uses it for the first fetch; a
  `PUT /api/apiker/spec-sources/{id}/insecure-tls` toggles it afterwards.
- Dashboard: a checkbox in the environment editor and in the module Source section (with the
  import form), default unchecked, labelled as skipping certificate verification with a warning
  style. The seeded environments start with it off.
- Tests: JSON round-trip defaults, resolver carries the environment flag, executor sends through
  the insecure handler only when asked (two fake handlers), import service passes the source flag,
  endpoint stores the form field, dashboard `tsc`.

### 1.2 Out of scope

- The network tool group (`curl`, OpenAPI readers) and any other HttpClient in the app; this is
  Apiker only, and the global network config is untouched.
- Certificate pinning, custom CA loading, or trusting a specific certificate; the option is an
  all-or-nothing skip for that environment or source.
- Committing; the user reviews before any commit.

---

## 2. Approaches considered

1. **Per environment and per spec source. (Selected, user decision.)** The switch travels with
   the configuration that needs it: a dev environment or a dev spec URL, while production
   environments and sources keep validation.
2. **Global Apiker config switch.** One toggle for every run and fetch; a single dev endpoint
   would weaken all traffic.
3. **Global network config switch.** Broadest; also changes the curl tools, which the user did
   not ask for.

---

## 3. Design

The models gain the flag with a default, so existing records and JSON stay valid. The resolver
copies the environment's flag onto `ApikerResolvedRequest`; the executor chooses between two
static clients (`Shared`, `SharedInsecure`) per call, and the test constructor keeps accepting one
handler while an overload takes the insecure one too. `FetchAsync` constructs its client with the
same callback when `insecureTls` is true and no client was supplied. The dashboard exposes two
checkboxes through the existing environment save and the new spec-source endpoint.

---

## 4. Verification

- `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter FullyQualifiedName~Apiker`
- `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter FullyQualifiedName~Apiker`
- `pnpm --filter eling-dashboard exec tsc --noEmit`
- A manual run against a self-signed https endpoint when one is available; otherwise the
  executor's client selection is pinned with fake handlers.

### Results

To be filled after implementation.
