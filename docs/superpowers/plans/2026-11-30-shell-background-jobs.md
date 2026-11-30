# Shell Background Jobs Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add long-running, detached shell jobs whose logs can be watched from a dedicated dashboard page, without changing the existing `shell_execute` contract.

**Architecture:** A new `ShellGuard` factors the five existing security gates so both tools share them verbatim. A detached process writes stdout/stderr and its own exit status to files under `<user-scope>/shell-jobs/`; a file-backed registry with a cross-process lock holds pid and process start ticks and reconciles dead or reused pids on read. Four MCP tools start/list/tail/stop jobs; five read-mostly REST endpoints feed a separate `/dashboard/shell-jobs` page.

**Tech Stack:** .NET 10 / C#, xUnit, CliWrap, `System.Diagnostics.Process`, ASP.NET Core minimal APIs, Next.js + React + TypeScript, Vitest, Eling MCP tool conventions.

**Spec:** `docs/superpowers/specs/2026-11-30-shell-background-jobs-design.md`

## Global Constraints

- No tuples in `Eling.Backend` (`CodeOrganizationConventionTests.NoTuples_BeyondAllowlist`): return named records such as `ShellGuardResult`, never `(bool, string)`.
- A file with more than one top-level type may only group small DTO records; put each service in its own file.
- Test logging uses `Microsoft.Extensions.Logging` `NullLogger<T>`, never `Debug.WriteLine`.
- No test may mutate `Environment.CurrentDirectory` or process-global `ELING_*` environment variables; xUnit collections run in parallel.
- Wire JSON is camelCase. `registry.json` is an internal camelCase document, not the snake_case hand-edited config format.
- The cap is 50 **finished** records with 7-day retention; running jobs are never pruned and a start is never refused for the cap (§1.1).
- The exit sidecar `<id>.exit` contains only an integer; it is written by the launched shell as its final action (§3.2).
- Route is `/dashboard/shell-jobs`; the sidebar gets a new top-level `Shell Jobs` item after `Shell`, not a sub-item of `Shell` (§1.1).
- No HTTP create route. Starting a job is MCP-only; the dashboard is read + stop + forget (§1.2, §3.5).
- Verification uses the host-native shell, never the Eling `shell_execute` tool being developed.
- Frontend: read the relevant guide under `src/frontend/Eling.Dashboard/node_modules/next/dist/docs/` before writing Next.js code (`AGENTS.md` there). Never run `pnpm build` while the dev server is on 4427; use `tsc --noEmit`.
- Commits: one logical change per commit; take an Eling commit lease on this checkout/branch before the first `git add` and again immediately before `git commit`, release it after the commit lands or fails; never use `--no-verify` or other hook bypass. The pre-commit hook runs the backend suite.
- Documentation in this repo never names proprietary third-party products; describe the mechanism instead.

## Review Focus

- **Blank command while the tool is disabled:** must still return `invalid_argument`, not `shell_disabled` — pinned in Task 1 `ShellGuardTests.BlankCommand_WinsOverDisabledGate` and the existing `ShellToolsTests` parity case.
- **Background start with a root-guardrail hit, a blocked fragment, or a path outside the workspace:** must refuse with the same code as `shell_execute` and must not launch a process — pinned in Task 1 `ShellGuardTests` parity cases and Task 3 `ShellJobToolTests.Start_RefusedByGuardrail`.
- **A pid reused by an unrelated process after the backend restarted:** must be `Lost` and must never be signalled by stop — pinned in Task 2 `ShellJobStoreTests.Reconcile_ReusedPid_BecomesLost` and Task 3 `ShellJobToolTests.Stop_ReusedPid_DoesNotSignal`.
- **More than 50 running jobs:** none may be dropped and a start must still succeed — pinned in Task 2 `ShellJobStoreTests.Retention_KeepsAllRunningJobs_EvictsOldestFinished`.
- **Unknown id and stop on a finished job:** `not_found` / 409, never an exception or an empty 200 — pinned in Task 3 `ShellJobToolTests` and Task 4 `ShellJobEndpointTests`.

---

### Task 1: Core records and the shared security gate

**Files:**
- Create `src/backend/Eling.Core/Shell/ShellJobStatus.cs`
- Create `src/backend/Eling.Core/Shell/ShellJobRecord.cs`
- Create `src/backend/Eling.Core/Shell/ShellJobLogTail.cs`
- Create `src/backend/Eling.Backend/Shell/ShellGuardResult.cs`
- Create `src/backend/Eling.Backend/Shell/ShellGuard.cs`
- Modify `src/backend/Eling.Backend/Mcp/Tools/ShellTools.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellGuardTests.cs`

**Interfaces:**
- Consumes: `ShellConfigStore.GetConfig()`, `ShellSessionRoot.Root`, `RootProtectionGuardrail.BlockedReason(string)`, `ShellConfig` rules.
- Produces:
  - `enum ShellJobStatus { Running, Exited, Stopped, Lost }`
  - `record ShellJobRecord { string Id; string Command; string WorkingDirectory; int Pid; long ProcessStartTicks; ShellJobStatus Status; DateTimeOffset StartedAt; DateTimeOffset? FinishedAt; int? ExitCode; string LogPath; string ExitCodePath; string? StopReason; }` (init-only properties, `with`-copyable)
  - `record ShellJobLogTail(string JobId, ShellJobStatus Status, string[] Lines, bool Truncated)`
  - `record ShellGuardResult { bool Ok; string Error; string Code; string Directory; }`
  - `sealed class ShellGuard(ShellConfigStore store, ShellSessionRoot sessionRoot, ILogger<ShellGuard>? logger)` with `ShellGuardResult Validate(string command, string workingDirectory)` and `static string ErrorEnvelope(string message, string code)`
  - `ShellGuard.ErrorEnvelope` returns exactly `{ ok: false, error, code }` with camelCase, the shape `ShellTools.Error` returns today.

- [ ] **Step 1: Write the failing gate and parity tests**

In `ShellGuardTests.cs`, with a temp `UserScope` and a real `ShellConfigStore`, write: `BlankCommand_WinsOverDisabledGate` (blank command + template config → `invalid_argument`), `DisabledCommand_IsRefusedBeforeGuardrail`, `GuardrailHit_BeforeBlockedPatternAndDirectory`, `BlockedFragment_IsCaseInsensitive`, `OutsideDirectory_IsSandboxViolation`, and `MissingDirectory_IsNotFound`. Assert `Ok`, `Code` and `Directory` on `ShellGuardResult`. Add one parity test that feeds the same input to `ShellGuard.Validate` and `ShellTools.ExecuteAsync` and asserts the same `code`.

- [ ] **Step 2: Run the tests and confirm they fail**

Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellGuard --artifacts-path .bin-test`
Expected: FAIL — the new types do not exist yet.

- [ ] **Step 3: Implement the records and `ShellGuard`**

Move the existing gate logic from `ShellTools.ExecuteAsync` into `Validate` without changing order, messages or codes: blank command → `shell_disabled` → `guardrail_violation` → `command_blocked` → resolve directory (`invalid_argument`) → existence (`not_found`) → boundary (`sandbox_violation`). `TryResolveDirectory`, `FindBlockedPattern`, `IsAllowedDirectory` and `IsUnder` move with it.

- [ ] **Step 4: Make `ShellTools` consume `ShellGuard`**

Replace the inline gate block in `ExecuteAsync` with `var result = _guard.Validate(command, workingDirectory); if (!result.Ok) return ShellGuard.ErrorEnvelope(result.Error, result.Code);` and pass `result.Directory` into `RunAsync`. Delete the moved private helpers and the old `Error` method; keep the progress tap and response shape untouched.

- [ ] **Step 5: Run both suites**

Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~Shell --artifacts-path .bin-test`
Expected: PASS, including all pre-existing `ShellToolsTests` with unchanged assertions.

- [ ] **Step 6: Commit**

Message: `refactor(shell): share the five execution gates between shell tools`

---

### Task 2: Job registry, process probe, retention and reconciliation

**Files:**
- Create `src/backend/Eling.Backend/Shell/ShellProcessState.cs`
- Create `src/backend/Eling.Backend/Shell/ShellProcessProbe.cs`
- Create `src/backend/Eling.Backend/Shell/ShellJobStore.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobStoreTests.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellProcessProbeTests.cs`

**Interfaces:**
- Consumes: `UserScope`, `ShellJobRecord`, `ShellJobStatus`, `ShellJobLogTail`, `ProcessStartTime.TryGetUtcTicks` convention (read start ticks of an arbitrary pid via `Process.GetProcessById(pid).StartTime.ToUniversalTime().Ticks`).
- Produces:
  - `enum ShellProcessState { Live, Gone, Reused }`
  - `sealed class ShellProcessProbe` with `ShellProcessState Check(int pid, long expectedStartTicks)` and `void KillTree(int pid)`; `static long ReadStartTicks(int pid)` returns `0` when the probe is denied.
  - `sealed class ShellJobStore(UserScope userScope, ShellProcessProbe probe, ILogger<ShellJobStore>? logger, Func<DateTimeOffset>? clock = null)` with `string JobDirectory`, `IReadOnlyList<ShellJobRecord> List()`, `ShellJobRecord? Get(string id)`, `ShellJobRecord Add(ShellJobRecord record)`, `ShellJobRecord Update(string id, Func<ShellJobRecord, ShellJobRecord> mutate)`, `bool Forget(string id)`, `ShellJobLogTail ReadTail(string id, int tail, int maxBytes)`.
  - `Add`/`Update`/`Forget` throw `KeyNotFoundException` for an unknown id; endpoints map that to 404.
  - `ReadTail` clamps `tail` to `[1,2000]`, `maxBytes` to `[1024,1048576]`, and returns the last `tail` lines within the byte budget with `Truncated = true` when older lines were cut.

- [ ] **Step 1: Write the failing store and probe tests**

`ShellJobStoreTests`: `FreshStore_CreatesEmptyRegistry`, `RoundTrip_PersistsEveryRecordField`, `ConcurrentMutations_AreSerializedByLock` (two store instances sharing one `UserScope`, one `Add` and one `Update` in parallel; both survive), `WriteFailure_LeavesPreviousRegistryIntact`, `Retention_KeepsAllRunningJobs_EvictsOldestFinished`, `Reconcile_LivePid_StaysRunning`, `Reconcile_DeadPidWithExitFile_BecomesExitedWithCode`, `Reconcile_DeadPidWithoutExitFile_BecomesLost`, `Reconcile_ReusedPid_BecomesLost`, `ReadTail_ClampsAndReportsTruncation`. Use a faked `ShellProcessProbe` via a `Check`/`ReadStartTicks` seam or a real short-lived child process; do not mock `Process` statics.
`ShellProcessProbeTests`: a spawned `ping`/`sleep`-style child is `Live`, a terminated child is `Gone`, and a changed start-tick value is `Reused`; `KillTree` terminates the child.

- [ ] **Step 2: Run and confirm failure**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobStore|FullyQualifiedName~ShellProcessProbe" --artifacts-path .bin-test`
Expected: FAIL — types missing.

- [ ] **Step 3: Implement `ShellProcessProbe` and `ShellJobStore`**

`registry.json` is `{ "jobs": [...] }`, camelCase, indented. Every read-modify-write acquires `registry.json.lock` with `FileStream(..., FileShare.None)` and bounded retry, then writes via temp file + `File.Move(overwrite: true)`; the OS releases the handle when a process dies, so no TTL is needed. `Load()` reconciles running pids and applies retention before returning. Retention: keep all `Running`, delete finished records older than 7 days, then keep the newest 50 finished; delete each removed record's `.log` and `.exit`. Reconciliation stamps `FinishedAt`, sets `ExitCode` from `<id>.exit` when present, otherwise `Lost` with null code. `Forget` refuses a `Running` job by throwing `InvalidOperationException`.

- [ ] **Step 4: Run and confirm pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobStore|FullyQualifiedName~ShellProcessProbe" --artifacts-path .bin-test`
Expected: PASS.

- [ ] **Step 5: Commit**

Message: `feat(shell): add durable background-job registry with pid reconciliation`

---

### Task 3: Detached launcher and the four MCP tools

**Files:**
- Create `src/backend/Eling.Backend/Shell/ShellJobLauncher.cs`
- Create `src/backend/Eling.Backend/Mcp/Tools/ShellJobTools.cs`
- Modify `src/backend/Eling.Backend/Mcp/McpServiceExtensions.cs` (both service-registration paths, near the existing `AddShellConfigStore` calls)
- Modify `src/backend/Eling.Backend/Tools/ToolCatalog.cs`
- Modify `src/backend/Eling.Backend/Mcp/ServerInstructions.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobLauncherTests.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobToolTests.cs`

**Interfaces:**
- Consumes: `ShellJobStore.JobDirectory`, `ShellJobStore.Add/Update/Get/List/ReadTail`, `ShellGuard.Validate`, `ShellGuard.ErrorEnvelope`, `ShellProcessProbe.Check/KillTree/ReadStartTicks`, `ShellSessionRoot.Root`.
- Produces:
  - `sealed class ShellJobLauncher(ShellJobStore store, ILogger<ShellJobLauncher>? logger)` with `ShellJobRecord Start(string command, string directory)`; it creates the record before launch, records pid and start ticks, and moves the record to `Lost` if launch fails.
  - `ShellJobTools` methods: `Task<string> StartAsync(string command, string workingDirectory = ".")`, `Task<string> ListAsync()`, `Task<string> LogAsync(string jobId, int? tail = null, int? maxBytes = null)`, `Task<string> StopAsync(string jobId)`.
  - Responses: start/stop `{ ok: true, ...record }`, list `{ jobs: [...] }`, log = `ShellJobLogTail`; failures use `ShellGuard.ErrorEnvelope` with `not_found` for an unknown id and `internal_error` for launch failure.

- [ ] **Step 1: Write the failing launcher and tool tests**

`ShellJobLauncherTests`: `LogFile_ExistsBeforeCommandFinishes`, `Command_RunsInWorkingDirectory`, `ExitFile_RecordsNonzeroExit`, `LaunchFailure_MarksRecordLost`, and a Windows-only test that the process is detached from its parent. `ShellJobToolTests`: `Start_ReturnsJobIdAndPid`, `Start_RefusedByGuardrail`, `Start_WhenDisabled_ReturnsShellDisabled`, `List_NewestFirst`, `Log_ReturnsTail`, `Stop_TreeTerminatedAndRecordStopped`, `Stop_ReusedPid_DoesNotSignal`, `UnknownJobId_ReturnsNotFound`, and `Catalog_ContainsTheFourNewTools` (asserts `ToolCatalog.Exists` for each; they need no template entry because tools are enabled by default unless disabled in `tools-policy.json`).

- [ ] **Step 2: Run and confirm failure**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobLauncher|FullyQualifiedName~ShellJobTool" --artifacts-path .bin-test`
Expected: FAIL — types missing.

- [ ] **Step 3: Implement the launcher**

Use the same shell resolution as `ShellTools`. Route stdout/stderr to OS file handles (never a live pipe the backend owns). Wrap the command so the shell writes its own final status to `<id>.exit` as its last action: `$?` on POSIX, delayed-expansion `!errorlevel!` under `cmd /v:on` on Windows. Apply platform detach (Windows: new detached process group; POSIX: new session); fail with `internal_error` when detachment cannot be guaranteed. The wrapper must not alter the command's working directory or final exit status.

- [ ] **Step 4: Implement the four tools and wire DI/catalog/instructions**

Add `shell_job_start`, `shell_job_list`, `shell_job_log`, `shell_job_stop` to `ToolCatalog` under `DiagnosticsGroup`, describe them in `ServerInstructions`, and register `ShellProcessProbe`, `ShellJobStore`, `ShellJobLauncher` and `ShellGuard` as singletons in **both** registration paths in `McpServiceExtensions.cs` so the dashboard host can resolve the same services later.

- [ ] **Step 5: Run and confirm pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobLauncher|FullyQualifiedName~ShellJobTool" --artifacts-path .bin-test`
Expected: PASS.

- [ ] **Step 6: Commit**

Message: `feat(shell): add background job MCP tools and detached launcher`

---

### Task 4: REST endpoints and endpoint tests

**Files:**
- Modify `src/backend/Eling.Backend/Endpoints/ShellEndpoints.cs`
- Test: `tests/Eling.Backend.Tests/ShellJobEndpointTests.cs`

**Interfaces:**
- Consumes: `ShellJobStore.List/Get/ReadTail/Update/Forget`, `ShellProcessProbe.Check/KillTree`, `ShellJobRecord`, `ShellJobLogTail`.
- Produces: `GET /api/shell/jobs`, `GET /api/shell/jobs/{id}`, `GET /api/shell/jobs/{id}/log?tail=&maxBytes=`, `POST /api/shell/jobs/{id}/stop`, `DELETE /api/shell/jobs/{id}`.

- [ ] **Step 1: Write the failing endpoint tests**

Follow the `GitIdentityEndpointTests` pattern: `[Collection(ElingDataDirCollection.Name)]`, `TestAppBuilder.CreateSelfContained(dashboardPort: port)`, `HttpClient` with `EnvelopeTestHandler`. Seed records through `ShellJobStore` from DI. Write `List_Empty`, `Get_UnknownId_Is404`, `Tail_ClampsAndReturnsLines`, `Stop_RunningJob_ReturnsStopped`, `Stop_FinishedJob_Is409`, `Forget_RunningJob_Is409`, `Forget_FinishedJob_DeletesRecordAndFiles`, `InvalidTail_Is400`, and a test that `POST /api/shell/jobs` does **not** exist (404) to pin the missing create route.

- [ ] **Step 2: Run and confirm failure**

Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpoint --artifacts-path .bin-test`
Expected: FAIL — routes missing.

- [ ] **Step 3: Implement the routes**

Map the five routes inside the existing `/api/shell` group. Stop verifies process identity before `KillTree`, then sets `Stopped`, `FinishedAt` and `StopReason = "stopped-by-user"` through `ShellJobStore.Update`. Map `KeyNotFoundException` to 404, `InvalidOperationException` to 409, invalid parameters to 400, and `IOException`/`UnauthorizedAccessException` to 500 — never a stale 200 with an empty list. No create route.

- [ ] **Step 4: Run and confirm pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter FullyQualifiedName~ShellJobEndpoint --artifacts-path .bin-test`
Expected: PASS.

- [ ] **Step 5: Commit**

Message: `feat(shell): expose background job read and stop endpoints`

---

### Task 5: Dedicated dashboard page and separate menu

**Files:**
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/page.tsx`
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobs.tsx`
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.tsx`
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/shell-jobs-client.ts`
- Create `src/frontend/Eling.Dashboard/src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`
- Modify `src/frontend/Eling.Dashboard/src/components/app-sidebar.tsx`
- Modify `docs/superpowers/specs/2026-11-30-shell-background-jobs-design.md` (record shipped deltas and verification results)

**Interfaces:**
- Consumes: the five routes from Task 4 via `apiFetch`; `ShellJobRecord` and `ShellJobLogTail` shapes from Tasks 1–2; `pageTitle` from `@/lib/page-title`; `DashboardHeader`, `Card`, `Button`, `Switch` primitives; `utcToLocal` from `@/lib/date-utils`.
- Produces: `/dashboard/shell-jobs` page, top-level `Shell Jobs` nav entry after `Shell`, `ShellJobsCard` with a job table, a log viewer polling `?tail=200`, Stop/Forget buttons and a pause control.

- [ ] **Step 1: Read the framework guide required by the frontend `AGENTS.md`**

Open the relevant guide under `src/frontend/Eling.Dashboard/node_modules/next/dist/docs/` for app-router pages and metadata before writing any page code; follow its deprecation notices.

- [ ] **Step 2: Write the failing component test**

Mock `apiFetch` and `next/navigation` as `DocsList.test.tsx` does. Assert: a running job row shows its status and pid; selecting it calls `/api/shell/jobs/<id>/log?tail=200` at least twice with a fake timer; pausing stops further calls; Stop calls `POST .../stop` with `POST`; Forget calls `DELETE`; an unknown job renders an inline error rather than a toast.

- [ ] **Step 3: Run and confirm failure**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`
Expected: FAIL — module missing.

- [ ] **Step 4: Implement the page and nav entry**

`page.tsx` stays a Server Component exporting `metadata: Metadata` via `pageTitle("Shell Jobs")`, with the client component in `ShellJobs.tsx`. `shell-jobs-client.ts` holds typed fetchers for list/tail/stop/forget. `ShellJobsCard` uses a master-detail layout: table on the left, log viewer on the right; poll only while a job is selected and not paused; fetch one final tail when a running job finishes. Add `Shell Jobs` to `navMain` immediately after `Shell` with its own icon; do not restructure `Shell` into a collapsible parent.

- [ ] **Step 5: Run the tests and type check**

Run: `pnpm --filter eling-dashboard exec vitest run src/app/dashboard/shell-jobs/ShellJobsCard.test.tsx`
Expected: PASS.
Run: `pnpm --filter eling-dashboard exec tsc --noEmit`
Expected: no errors. Do not run a production build while the dev server is on 4427.

- [ ] **Step 6: Update the spec with the shipped deltas and verification results, then commit**

Record in the spec §4 that all six phases shipped, the routes and tools that actually landed, and the verification commands with their results. Commit with message: `feat(dashboard): add separate shell jobs monitoring page`
