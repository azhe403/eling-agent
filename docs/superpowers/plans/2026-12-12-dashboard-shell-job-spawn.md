# Dashboard Dev Server as a Shell Job Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let the dashboard's Next.js dev server on 4427 live as a managed shell job so a backend restart adopts it instead of losing it, behind a flag that restores today's behaviour.

**Architecture:** `FrontendDevSpawner` keeps its reconcile loop and health policy, but the process lifecycle moves behind `IFrontendProcessHome`: a CliWrap implementation (today's code, the revert path) and a shell-job implementation over `ShellJobStore`/`ShellJobLauncher`/`ShellProcessProbe`. Jobs get an optional `Tag` so the loop can adopt `dashboard-dev` after a restart. `ELING_DASHBOARD_SPAWNER` selects the home.

**Tech Stack:** .NET 10, ASP.NET Core, System.Text.Json, xUnit, CliWrap.

**Spec:** `docs/superpowers/specs/2026-12-10-dashboard-shell-job-spawn-design.md`

**Status note (2026-12-12):** `Tag` support (record field, `ShellJobLauncher.Start` parameter, restart carry-over and the MCP projection) was added from another session in this shared checkout. Tasks 1-2 below are superseded - verify the field exists, then skip them. The dashboard tag constant lives on `ShellJobFrontendProcessHome` (`DashboardTag = "dashboard-dev"`).

## Global Constraints

- **Commit lease:** before every `git add` / `git commit`, take the Eling commit lease (`commit_lease`) for this checkout and branch; release it (`commit_release`) immediately after the commit lands or fails. This checkout is shared with other sessions.
- **File-scoped staging:** stage only the files named by the task. Run `git status --short` first; if any named file already carries foreign changes, stop and report instead of sweeping them in.
- **No hook bypass:** never `--no-verify`, `-n`, `HUSKY=0` or `LEFTHOOK=0`. The pre-commit hook runs the backend tests (~3 min); take the lease with `ttl_seconds: 1800`.
- **Inner-loop tests:** `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~<ClassName>"`. The full suite takes ~16-17 minutes and must run as a shell job before handoff.
- **Do not touch `CHANGELOG.md`** in this checkout: it already carries foreign edits from another session.
- No frontend code changes, so the 4427 dev-server build caution does not apply; if anything frontend is touched, type-check with `pnpm --filter eling-dashboard exec tsc --noEmit`, never `pnpm build`.
- Windows: the Eling shell is `cmd.exe`; the harness shell is pwsh. Use pwsh only for harness commands.

## Review Focus

- **Backend restart mid-startup:** the new loop must adopt the job's persisted `StartedAt` and must not spawn a second dev server while the first is still compiling.
- **Two workspaces, one machine:** adoption must match `Tag` AND the repo root, so one workspace never stops or adopts another's dashboard job.
- **Recycled pid:** `Stop` must never signal a pid whose start ticks no longer match the record.
- **Flag back to `backend` with a dashboard job still running:** the legacy path must neither kill nor duplicate it; the port probe decides.
- **User stops the job from the page while the loop is healthy:** the next round finds no live job and starts a new one - expected, but worth seeing in the manual check.

---

### Task 1: Persist a Tag on shell job records

**Files:**
- Create: `src/backend/Eling.Core/Shell/ShellJobTags.cs`
- Modify: `src/backend/Eling.Core/Shell/ShellJobRecord.cs`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobStoreTests.cs`

**Interfaces:**
- Produces: `public static class ShellJobTags { public const string DashboardDev = "dashboard-dev"; }`
- Produces: `ShellJobRecord.Tag` (`string?`, init, default null)

- [ ] **Step 1: Write the failing test**

Add to `ShellJobStoreTests`, next to `RoundTrip_PersistsEveryRecordField`:

```csharp
[Fact]
public void RoundTrip_PersistsTag()
{
    var job = Job("a", ShellJobStatus.Exited, 42, _now)
        with { Tag = ShellJobFrontendProcessHome.DashboardTag };

    NewStore().Add(job);

    Assert.Equal(ShellJobFrontendProcessHome.DashboardTag, NewStore().Get("a")!.Tag);
}
```

- [ ] **Step 2: Run it and confirm it fails**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobStoreTests"`
Expected: compile error - `ShellJobRecord` has no `Tag` and `ShellJobTags` does not exist.

- [ ] **Step 3: Implement**

`ShellJobRecord`: add `public string? Tag { get; init; }` after `Command`.

`ShellJobTags`: a one-line static class in namespace `Eling.Core.Shell` holding the constant above, with a summary saying it is internal metadata, not shown in the chat projection.

- [ ] **Step 4: Run the tests and confirm they pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobStoreTests"`
Expected: PASS, including the existing round-trip and retention tests.

- [ ] **Step 5: Commit (under the lease, Global Constraints)**

```bash
git add src/backend/Eling.Core/Shell/ShellJobTags.cs src/backend/Eling.Core/Shell/ShellJobRecord.cs tests/Eling.Backend.Tests/Shell/ShellJobStoreTests.cs
git commit -m "feat(shell): carry an optional tag on shell job records"
```

---

### Task 2: Record the tag at launch and keep it across restart

**Files:**
- Modify: `src/backend/Eling.Backend/Shell/ShellJobLauncher.cs`
- Modify: `src/backend/Eling.Backend/Endpoints/ShellEndpoints.cs:170-173`
- Test: `tests/Eling.Backend.Tests/Shell/ShellJobLauncherTests.cs`, `tests/Eling.Backend.Tests/ShellJobEndpointTests.cs`

**Interfaces:**
- Consumes: `ShellJobRecord.Tag` (Task 1)
- Produces: `ShellJobLauncher.Start(string command, string directory, IReadOnlyDictionary<string, string>? environment = null, string? tag = null) -> ShellJobRecord`

- [ ] **Step 1: Write the failing launcher test**

In `ShellJobLauncherTests`, using its existing `_store`, `_launcher` and short-lived command helpers:

```csharp
[Fact]
public void Start_RecordsTag()
{
    var record = _launcher.Start(PrintWorkingDirectory, _workspace, tag: ShellJobFrontendProcessHome.DashboardTag);

    Assert.Equal(ShellJobFrontendProcessHome.DashboardTag, _store.Get(record.Id)!.Tag);
}
```

- [ ] **Step 2: Run it and confirm it fails**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobLauncherTests"`
Expected: compile error - `Start` has no `tag` parameter.

- [ ] **Step 3: Implement the launcher parameter**

In `ShellJobLauncher.Start`, add `string? tag = null` after `environment`, and set `Tag = tag` in the `ShellJobRecord` initializer. Existing callers keep compiling.

- [ ] **Step 4: Run it and confirm it passes**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobLauncherTests"`
Expected: PASS.

- [ ] **Step 5: Write the failing endpoint test**

In `ShellJobEndpointTests`, follow the neighbouring restart test (seed -> `EnableShell()` -> `POST /api/shell/jobs/{id}/restart`) and assert the replacement:

```csharp
[Fact]
public async Task Restart_CarriesTag()
{
    var seeded = Seed("a", ShellJobStatus.Exited);
    _store!.Update(seeded.Id, record => record with { Tag = ShellJobFrontendProcessHome.DashboardTag });
    EnableShell();

    var response = await _client!.PostAsync("/api/shell/jobs/a/restart", null);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var replacement = _store.List().First(job => job.Id != "a");
    Assert.Equal(ShellJobFrontendProcessHome.DashboardTag, replacement.Tag);
}
```

(Adjust the seed helper if an existing overload already sets the record; the assertion is the contract.)

- [ ] **Step 6: Run it and confirm it fails**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobEndpointTests"`
Expected: FAIL - the replacement record's `Tag` is null.

- [ ] **Step 7: Implement**

In the restart handler, pass `current.Tag` as the fourth argument of `launcher.Start(...)`.

- [ ] **Step 8: Run it and confirm it passes**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobEndpointTests"`
Expected: PASS.

- [ ] **Step 9: Commit (under the lease)**

```bash
git add src/backend/Eling.Backend/Shell/ShellJobLauncher.cs src/backend/Eling.Backend/Endpoints/ShellEndpoints.cs tests/Eling.Backend.Tests/Shell/ShellJobLauncherTests.cs tests/Eling.Backend.Tests/ShellJobEndpointTests.cs
git commit -m "feat(shell-jobs): keep a job's tag across restart"
```

---

### Task 3: Resolve the spawner flag

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/FrontendReconcile.cs`
- Test: `tests/Eling.Backend.Tests/FrontendReconcileTests.cs`

**Interfaces:**
- Produces: `internal enum FrontendSpawner { ShellJob, Backend }`
- Produces: `public static FrontendSpawner FrontendReconcile.ResolveSpawner(string? raw)`

- [ ] **Step 1: Write the failing theory**

```csharp
[Theory]
[InlineData("backend", FrontendSpawner.Backend)]
[InlineData("BACKEND", FrontendSpawner.Backend)]
[InlineData("shell-job", FrontendSpawner.ShellJob)]
[InlineData("", FrontendSpawner.ShellJob)]
[InlineData(null, FrontendSpawner.ShellJob)]
[InlineData("garbage", FrontendSpawner.ShellJob)]
public void ResolveSpawner_Matrix(string? raw, FrontendSpawner expected)
    => Assert.Equal(expected, FrontendReconcile.ResolveSpawner(raw));
```

- [ ] **Step 2: Run it and confirm it fails**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~FrontendReconcileTests"`
Expected: compile error - `FrontendSpawner` does not exist.

- [ ] **Step 3: Implement**

In `FrontendReconcile.cs`, next to `IsWatchEnabled`:

```csharp
internal enum FrontendSpawner { ShellJob, Backend }

public static FrontendSpawner ResolveSpawner(string? raw) =>
    raw?.Trim().ToLowerInvariant() == "backend" ? FrontendSpawner.Backend : FrontendSpawner.ShellJob;
```

Add a summary: the default is `shell-job`; `backend` is the revert path; unknown values never select the legacy path by accident.

- [ ] **Step 4: Run it and confirm it passes**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~FrontendReconcileTests"`
Expected: PASS.

- [ ] **Step 5: Commit (under the lease)**

```bash
git add src/backend/Eling.Backend/Bootstrap/FrontendReconcile.cs tests/Eling.Backend.Tests/FrontendReconcileTests.cs
git commit -m "feat(frontend): add a flag to choose the dashboard dev spawner"
```

---

### Task 4: Extract the process-home seam with the CliWrap home

**Files:**
- Create: `src/backend/Eling.Backend/Bootstrap/IFrontendProcessHome.cs`
- Create: `src/backend/Eling.Backend/Bootstrap/CliWrapFrontendProcessHome.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/FrontendDevSpawner.cs`

**Interfaces:**
- Produces:
```csharp
internal interface IFrontendProcessHome
{
    bool IsAlive { get; }
    DateTimeOffset? StartedAt { get; }
    void Adopt();
    void Start(int backendPort, ILogger logger);
    void Stop(ILogger logger);
}
```

- [ ] **Step 1: Create the interface**

The file above, with a summary explaining: it owns process identity and lifecycle only; health policy, grace and backoff stay in the loop.

- [ ] **Step 2: Move the current process code into `CliWrapFrontendProcessHome`**

Move `session.Running`, `session.RootProcessId` and `session.SpawnedAt`, the body of `StartFrontend` (as `Start`) and `KillOwnSpawn` (as `Stop`) into the new class. `IsAlive` is `_running is { IsCompleted: false }`; `StartedAt` is `_startedAt`; `Adopt()` is empty. Keep the existing comments about root-pid tree kill and stderr tail with the moved code.

- [ ] **Step 3: Rewire the loop with no behaviour change**

`FrontendSession` keeps only `ConsecutiveFailures`, `ConsecutiveSilentProbes`, `RespondedSinceSpawn`. `ReconcileLoopAsync` creates `IFrontendProcessHome home = new CliWrapFrontendProcessHome();` at the top (the flag wiring comes in Task 6). `IsStarting` reads `home.StartedAt`; `childAlive` reads `home.IsAlive`; `ApplyActionAsync` calls `home.Stop(logger)` and `home.Start(backendPort, logger)`; the abort branch clears loop state only.

- [ ] **Step 4: Verify the existing tests still pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~FrontendReconcileTests|FullyQualifiedName~FrontendStderrTailTests"`
Expected: PASS (no test changes).

- [ ] **Step 5: Build the backend**

Run: `dotnet build src/backend/Eling.Backend/Eling.Backend.csproj -v q`
Expected: success, no warnings introduced.

- [ ] **Step 6: Commit (under the lease)**

```bash
git add src/backend/Eling.Backend/Bootstrap/IFrontendProcessHome.cs src/backend/Eling.Backend/Bootstrap/CliWrapFrontendProcessHome.cs src/backend/Eling.Backend/Bootstrap/FrontendDevSpawner.cs
git commit -m "refactor(frontend): extract the dev-server process home behind an interface"
```

---

### Task 5: Shell-job process home

**Files:**
- Create: `src/backend/Eling.Backend/Bootstrap/ShellJobFrontendProcessHome.cs`
- Test: `tests/Eling.Backend.Tests/ShellJobFrontendProcessHomeTests.cs`

**Interfaces:**
- Consumes: `IFrontendProcessHome` (Task 4), `ShellJobRecord.Tag` (Task 1), `ShellJobLauncher.Start(..., tag:)` (Task 2)
- Produces: `internal sealed class ShellJobFrontendProcessHome : IFrontendProcessHome`, constructor `(ShellJobStore store, ShellJobLauncher launcher, ShellProcessProbe probe, string repoRoot, string command = "pnpm dev:frontend")`

- [ ] **Step 1: Write the failing tests**

New test file following `ShellJobStoreTests`' temp-scope pattern: `_root = Path.Combine(Path.GetTempPath(), $"eling-dashboard-home-{Guid.NewGuid():N}")`, `new UserScope(_root)`, a `FakeProbe : ShellProcessProbe` that returns a settable state and records `KilledPids`, a real `ShellJobStore` and `ShellJobLauncher` over it, and `_repoRoot = Path.Combine(_root, "repo")` (create it).

```csharp
[Fact]
public void Adopt_FindsLiveDashboardJob()
{
    var record = _store.Add(Job("a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
    _probe.State = ShellProcessState.Live;
    var home = new ShellJobFrontendProcessHome(_store, _launcher, _probe, _repoRoot);

    home.Adopt();

    Assert.True(home.IsAlive);
    Assert.Equal(record.StartedAt, home.StartedAt);
}

[Fact]
public void Adopt_IgnoresForeignTagAndDirectory()
{
    _store.Add(Job("a", ShellJobStatus.Running, pid: 42, tag: "something-else"));
    _store.Add(Job("b", ShellJobStatus.Running, pid: 43, tag: ShellJobFrontendProcessHome.DashboardTag, directory: Path.Combine(_root, "other")));
    _probe.State = ShellProcessState.Live;
    var home = new ShellJobFrontendProcessHome(_store, _launcher, _probe, _repoRoot);

    home.Adopt();

    Assert.False(home.IsAlive);
}

[Fact]
public void Start_RecordsDashboardTagAndEnvironment()
{
    var home = new ShellJobFrontendProcessHome(_store, _launcher, _probe, _repoRoot,
        command: OperatingSystem.IsWindows() ? "echo %ELING_BACKEND_PORT%" : "echo $ELING_BACKEND_PORT");

    home.Start(backendPort: 4417, NullLogger.Instance);

    var record = Assert.Single(_store.List());
    Assert.Equal(ShellJobFrontendProcessHome.DashboardTag, record.Tag);
    Assert.Equal("4417", _store.ReadEnvironment(record.Id)["ELING_BACKEND_PORT"]);
}

[Fact]
public void Stop_KillsLiveJobAndMarksItStopped()
{
    var record = _store.Add(Job("a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
    _probe.State = ShellProcessState.Live;
    var home = new ShellJobFrontendProcessHome(_store, _launcher, _probe, _repoRoot);
    home.Adopt();

    home.Stop(NullLogger.Instance);

    Assert.Equal([42], _probe.KilledPids);
    Assert.Equal(ShellJobStatus.Stopped, _store.Get("a")!.Status);
}

[Fact]
public void Stop_NeverSignalsARecycledPid()
{
    _store.Add(Job("a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
    _probe.State = ShellProcessState.Live;
    var home = new ShellJobFrontendProcessHome(_store, _launcher, _probe, _repoRoot);
    home.Adopt();
    _probe.State = ShellProcessState.Reused;

    home.Stop(NullLogger.Instance);

    Assert.Empty(_probe.KilledPids);
}
```

The local `Job(...)` helper mirrors `ShellJobStoreTests.Job` and takes `tag`, `directory` (default `_repoRoot`) and `started` (default a fixed `_now`) parameters. `Start_RecordsDashboardTagAndEnvironment` spawns a real short command, so keep it identical in spirit to `ShellJobLauncherTests` (a process that exits at once).

- [ ] **Step 2: Run them and confirm they fail**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobFrontendProcessHomeTests"`
Expected: compile error - the class does not exist.

- [ ] **Step 3: Implement `ShellJobFrontendProcessHome`**

- `_job` is the current `ShellJobRecord?`.
- `Adopt()`: newest `store.List()` row where `Tag == ShellJobFrontendProcessHome.DashboardTag`, `Status == Running`, `Path.GetFullPath(WorkingDirectory)` equals the repo root (OrdinalIgnoreCase on Windows), and `probe.Check(pid, ticks) == Live`.
- `Start(backendPort, logger)`: `launcher.Start(_command, _repoRoot, new Dictionary<string, string> { ["ELING_BACKEND_PORT"] = backendPort.ToString() }, ShellJobFrontendProcessHome.DashboardTag)`; keep it only when the returned status is `Running`; log the job id and pid at INFO.
- `Stop(logger)`: drop `_job`; re-read by id; if `Running`, kill the tree only when `probe.Check(...) == Live`, then `store.Update(id, r => r.Status == Running ? r with { Status = Stopped, FinishedAt = DateTimeOffset.UtcNow, StopReason = "frontend-restart" } : r)`.
- `IsAlive`: `_job` is `Running` and the probe says `Live`.
- `StartedAt`: `_job?.StartedAt`.

- [ ] **Step 4: Run them and confirm they pass**

Run: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~ShellJobFrontendProcessHomeTests"`
Expected: PASS.

- [ ] **Step 5: Commit (under the lease)**

```bash
git add src/backend/Eling.Backend/Bootstrap/ShellJobFrontendProcessHome.cs tests/Eling.Backend.Tests/ShellJobFrontendProcessHomeTests.cs
git commit -m "feat(frontend): manage the dashboard dev server as a shell job"
```

---

### Task 6: Wire the flag into the dev loop and verify live

**Files:**
- Modify: `src/backend/Eling.Backend/Bootstrap/FrontendDevSpawner.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/HttpLoop.cs`
- Modify: `docs/superpowers/specs/2026-12-10-dashboard-shell-job-spawn-design.md` (status + verification record)

**Interfaces:**
- Consumes: `FrontendReconcile.ResolveSpawner` (Task 3), both homes (Tasks 4-5)
- Produces: `FrontendDevSpawner.TrySpawn(ProjectContext context, int backendPort, ILogger logger, IServiceProvider? services = null, CancellationToken cancellationToken = default)`

- [ ] **Step 1: Select the home in `TrySpawn`**

Read the flag once:
`var spawner = FrontendReconcile.ResolveSpawner(Environment.GetEnvironmentVariable("ELING_DASHBOARD_SPAWNER"));`
Log it at INFO. Build:
```csharp
IFrontendProcessHome home = spawner == FrontendSpawner.ShellJob && services is not null
    ? new ShellJobFrontendProcessHome(
        services.GetRequiredService<ShellJobStore>(),
        services.GetRequiredService<ShellJobLauncher>(),
        services.GetRequiredService<ShellProcessProbe>(),
        repoRoot)
    : new CliWrapFrontendProcessHome();
```
When the flag says `shell-job` but `services` is null, log one WARN and use the CliWrap home (this is the test/no-DI path, not a production path).

- [ ] **Step 2: Pass the services from `HttpLoop`**

At the `TrySpawnPnpmFrontend(context, dashboardPort, feLogger, cancellationToken)` call in `HttpLoop.RunAsync`, pass `app.Services`:
`TrySpawnPnpmFrontend(context, dashboardPort, feLogger, app.Services, cancellationToken)` and forward it through the private helper.

- [ ] **Step 3: Retry adoption each round**

In `ReconcileOnceAsync`, before deciding, `if (!home.IsAlive) home.Adopt();` (idempotent; covers a job restarted from the page). Do not adopt right after `home.Stop` in the same round - the record is already `Stopped`.

- [ ] **Step 4: Build and run the frontend test set**

Run: `dotnet build src/backend/Eling.Backend/Eling.Backend.csproj -v q`
Then: `dotnet test tests/Eling.Backend.Tests --filter "FullyQualifiedName~FrontendReconcileTests|FullyQualifiedName~FrontendStderrTailTests|FullyQualifiedName~ShellJobFrontendProcessHomeTests"`
Expected: success, all PASS.

- [ ] **Step 5: Run the full backend suite as a shell job**

Run as an Eling shell job (it takes ~16-17 min):
`dotnet test tests/Eling.Backend.Tests`
Expected: all tests pass. Report the exact count.

- [ ] **Step 6: Manual verification**

With the dev backend started from this repo (a `pnpm dev:backend` / `dotnet run` host, not through a kill-on-close relay):

1. `ELING_WATCH_DASHBOARD=1 ELING_DASHBOARD_SPAWNER=shell-job`: the Shell Jobs page shows a `dashboard-dev` job, its log streams `next dev`, and 4427 serves.
2. Restart the backend host: the job stays `Running`, the new backend log says it adopted it, and 4427 keeps serving.
3. Stop the job from the Shell Jobs page: within a probe round the loop starts a new one.
4. `ELING_DASHBOARD_SPAWNER=backend`: no new job row, `[pnpm-dev]` lines return to the backend log.
5. Known limitation to re-check, not fix: under DevRelay the job dies with the relay's job object.

- [ ] **Step 7: Update the design doc**

Set its Status to `Implemented (verified <date>)`, append one line per manual check with its result, and note any deviation from this plan. This doc is the living record - no separate report.

- [ ] **Step 8: Commit (under the lease)**

```bash
git add src/backend/Eling.Backend/Bootstrap/FrontendDevSpawner.cs src/backend/Eling.Backend/Bootstrap/HttpLoop.cs docs/superpowers/specs/2026-12-10-dashboard-shell-job-spawn-design.md
git commit -m "feat(frontend): run the dashboard dev server as a shell job behind a flag"
```
