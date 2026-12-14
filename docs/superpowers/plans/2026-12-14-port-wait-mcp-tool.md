# port_wait MCP Tool Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a read-only `port_wait` MCP tool that waits for one or more local TCP ports to accept connections (`mode` all/any), always bounded by a timeout, with an optional HTTP health check.

**Architecture:** A `[McpServerToolType]` class in `Mcp/Tools` is auto-discovered by `WithToolsFromAssembly()`. Readiness reuses `DashboardPort.IsLoopbackListening`, the poll loop ends when the all/any condition holds or the deadline passes, and a timeout returns a normal unsatisfied result instead of throwing. Result DTOs live in `Dtos/PortWaitDtos.cs` because an MCP tool file may hold exactly one top-level type.

**Tech Stack:** .NET 10, C# 13, MCP C# SDK (`ModelContextProtocol.Server`), xUnit per-csproj, `System.Net.Sockets.TcpListener` in tests.

**Spec:** `docs/superpowers/specs/2026-12-14-port-wait-mcp-tool-design.md`

## Global Constraints

- All code, comments, tests and docs in **English**.
- Tool name is `port_wait`, group is `diagnostics`. `ToolCatalog.All` and the `[McpServerTool]` attributes must agree (`ToolCatalogTests`).
- `Mcp/Tools/*` files hold exactly one top-level type; DTOs go to `Dtos/PortWaitDtos.cs`. Multi-parameter records are chopped one parameter per line. No tuples. Every `catch` body must do something (assign, log, rethrow) - a silent catch fails `CodeOrganizationConventionTests`.
- Loopback only (`127.0.0.1` / `::1`). No remote host parameter.
- The wait is always bounded: `timeoutMs` is clamped to `[100, 600000]`. There is no unbounded mode.
- Read-only: never start, kill or modify a process.
- Poll interval is 250 ms.
- **No commits without an explicit user request.** Do not run `git add` or any git-index command unless the user asks; this checkout is shared with other sessions.
- Touch only the files listed in the tasks. Never stage another session's work.
- Run tests per-csproj, never solution-wide chained commands.

## Review Focus

- A port bound only on IPv6 `::1`: it must still count as ready, since Kestrel here listens on both loopback families. Pinned in Task 1.
- A service that accepts TCP but answers `/health` with 500 or is slow: it must not count as ready, the wait must keep the overall deadline, and `lastError` must name the HTTP failure. Pinned in Task 2.
- `timeoutMs` shorter than one probe cycle: the call must return promptly at the deadline, never hang on a blocking connect or HTTP read. Pinned in Tasks 1 and 2.
- Cancellation mid-wait (client disconnects): `OperationCanceledException` promptly, with no pending delay left behind. Pinned in Task 1.
- `any` mode where the first port never becomes ready and a later one does: it must return on the later port and report the first as not ready. Pinned in Task 1.

---

### Task 1: PortWait DTOs and the core TCP wait

**Files:**
- Create: `src/backend/Eling.Backend/Dtos/PortWaitDtos.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/PortWaitTool.cs`
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs` (one entry in `DiagnosticsGroup`)
- Test: `tests/Eling.Backend.Tests/PortWaitToolTests.cs`

**Interfaces:**
- Consumes: `DashboardPort.IsLoopbackListening(int port)` from `Eling.Backend.Bootstrap`.
- Produces:
  - `public sealed record PortWaitEntry(int Port, bool Ready, long? ReadyAfterMs, string? LastError)` - one parameter per line in the source.
  - `public sealed record PortWaitResult(bool Satisfied, string Mode, int TimeoutMs, long ElapsedMs, IReadOnlyList<PortWaitEntry> Ports)` - one parameter per line.
  - `public sealed class PortWaitTool` with constructor `(ILogger<PortWaitTool>? logger = null)` and
    `Task<PortWaitResult> WaitAsync(int[] ports, string mode = "all", int timeoutMs = 60000, string? healthPath = null, CancellationToken cancellationToken = default)`.
  - `ToolCatalog.DiagnosticsGroup` gains `new("port_wait", DiagnosticsGroup, "Wait until local ports accept connections (mode all/any, bounded by timeout; optional HTTP health check).")`.

- [ ] **Step 1: Write failing tests**

Helpers in `PortWaitToolTests`:

```csharp
private static TcpListener StartListening(int port = 0)
{
    var listener = new TcpListener(IPAddress.Loopback, port);
    listener.Start();
    return listener;
}

private static int ClosedPort()
{
    var listener = StartListening();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}
```

Tests, each with its own `TcpListener` disposed in the test:

```csharp
[Fact]
public async Task All_AlreadyReady_SatisfiedImmediately()
{
    using var a = StartListening();
    using var b = StartListening();
    var result = await new PortWaitTool().WaitAsync([PortOf(a), PortOf(b)], "all", 5000);
    Assert.True(result.Satisfied);
    Assert.All(result.Ports, entry => Assert.True(entry.Ready));
    Assert.All(result.Ports, entry => Assert.NotNull(entry.ReadyAfterMs));
}

[Fact]
public async Task All_WaitsForLatePort()
{
    using var ready = StartListening();
    var latePort = ClosedPort();
    _ = Task.Run(async () =>
    {
        await Task.Delay(200);
        late.Listener.Start();
    });
    var result = await new PortWaitTool().WaitAsync([PortOf(ready), latePort], "all", 5000);
    Assert.True(result.Satisfied);
    Assert.True(result.Ports.Single(p => p.Port == latePort).Ready);
}

[Fact]
public async Task Any_ReturnsWhenOneReady_OtherReportedNotReady()
{
    var never = ClosedPort();
    using var ready = StartListening();
    var result = await new PortWaitTool().WaitAsync([never, PortOf(ready)], "any", 5000);
    Assert.True(result.Satisfied);
    Assert.False(result.Ports.Single(p => p.Port == never).Ready);
}

[Fact]
public async Task Any_FirstNeverReady_SecondReadyLater()
{
    var never = ClosedPort();
    using var ready = StartListening();
    var result = await new PortWaitTool().WaitAsync([never, PortOf(ready)], "any", 5000);
    Assert.True(result.Satisfied);
    Assert.NotNull(result.Ports.Single(p => p.Port == PortOf(ready)).ReadyAfterMs);
}

[Fact]
public async Task Timeout_ReturnsUnsatisfied_NormalResult()
{
    var closed = ClosedPort();
    var result = await new PortWaitTool().WaitAsync([closed], "all", 300);
    Assert.False(result.Satisfied);
    Assert.True(result.ElapsedMs >= 300);
    Assert.NotNull(result.Ports.Single().LastError);
}

[Fact]
public async Task Timeout_ShorterThanProbeCycle_StillReturns()
{
    var closed = ClosedPort();
    var started = Stopwatch.StartNew();
    var result = await new PortWaitTool().WaitAsync([closed], "all", 100);
    Assert.False(result.Satisfied);
    Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
}

[Fact]
public async Task Ipv6OnlyListener_CountsReady()
{
    // Skip when !Socket.OSSupportsIPv6.
    var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var result = await new PortWaitTool().WaitAsync([port], "all", 5000);
    Assert.True(result.Satisfied);
}

[Fact]
public async Task DuplicatePorts_ReportedOnce() { /* [p, p] -> Assert.Single(result.Ports) */ }

[Fact]
public async Task InvalidPorts_Throw()
{
    await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([]));
    await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([0]));
    await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([70000]));
}

[Fact]
public async Task UnknownMode_Throws()
    => await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([ClosedPort()], "nope"));

[Fact]
public async Task PreCancelled_ThrowsOperationCanceled()
{
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(
        () => new PortWaitTool().WaitAsync([ClosedPort()], "all", 5000, cancellationToken: cts.Token));
}
```

Add `NullMode_DefaultsToAll` (`mode: null!` behaves as `"all"`). Add a test asserting `ToolCatalog.MembersOf(ToolCatalog.DiagnosticsGroup)` contains `port_wait`.

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait"`
Expected: FAIL - `PortWaitTool` / `PortWaitResult` not found.

- [ ] **Step 3: Implement**

`Dtos/PortWaitDtos.cs`: the two records above, one parameter per line.

`Mcp/Tools/PortWaitTool.cs`:

- Normalize `mode`: null/blank -> `"all"`; else trim + lowercase; only `all`/`any` accepted, otherwise `ArgumentException`.
- Validate `ports`: non-null, non-empty, every value in `1..65535`, otherwise `ArgumentException`. Deduplicate preserving input order.
- Clamp `timeoutMs` with `Math.Clamp(timeoutMs, 100, 600_000)`.
- Start a `Stopwatch`; loop: `cancellationToken.ThrowIfCancellationRequested()`; probe every port that is not ready yet (all pending ports before deciding, so an `any` stop still reports this tick's state of the others); compute satisfied (`all` = every port ready, `any` = at least one); break when satisfied; compute remaining = timeout - elapsed and break when `<= 0`; else `await Task.Delay((int)Math.Min(250, remaining), cancellationToken)`.
- Record `readyAfterMs` from the stopwatch per port, and `lastError` per port (TCP failure: `"no loopback listener accepted a connection"`).
- Build `PortWaitResult` in input order and return it; a timeout is a normal unsatisfied result, not an exception.
- No `healthPath` behavior yet - accept the parameter but ignore it in this task (Task 2 wires it).
- Add the `ToolCatalog` entry in the same task so `ToolCatalogTests` stays green.

- [ ] **Step 4: Run to verify green**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait"`
Then: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ToolCatalogTests"`
Expected: PASS, IPv6 test skipped only when the platform does not support IPv6.

- [ ] **Step 5: Report**

Report files changed and `git status --short`. Do not stage.

---

### Task 2: Optional HTTP health path

**Files:**
- Modify: `src/backend/Eling.Backend/Mcp/Tools/PortWaitTool.cs`
- Test: `tests/Eling.Backend.Tests/PortWaitToolTests.cs`

**Interfaces:**
- Consumes: the `WaitAsync` signature from Task 1.
- Produces: `healthPath` behavior - a port counts ready only when TCP is up **and** `GET http://127.0.0.1:{port}{healthPath}` answers 2xx.

- [ ] **Step 1: Write failing tests**

Add a raw HTTP responder helper (accept loop until the listener is stopped, one response per connection):

```csharp
private static TcpListener StartHttpResponder(int status, int delayMs = 0)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    _ = Task.Run(async () =>
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (Exception ex) { TestLogs.Log("responder accept ended", ex); return; }
            using (client)
            {
                var stream = client.GetStream();
                await stream.ReadAsync(new byte[2048]);
                if (delayMs > 0) await Task.Delay(delayMs);
                var response = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status} X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response);
            }
        }
    });
    return listener;
}
```

```csharp
[Fact]
public async Task HealthPath_200_IsReady()
{
    using var responder = StartHttpResponder(200);
    var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 5000, "/health");
    Assert.True(result.Satisfied);
}

[Fact]
public async Task HealthPath_500_NotReady_LastErrorNamesStatus()
{
    using var responder = StartHttpResponder(500);
    var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 300, "/health");
    Assert.False(result.Satisfied);
    Assert.Contains("500", result.Ports.Single().LastError);
}

[Fact]
public async Task HealthPath_WithoutLeadingSlash_IsNormalized()
{
    using var responder = StartHttpResponder(200);
    var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 5000, "health");
    Assert.True(result.Satisfied);
}

[Fact]
public async Task HealthPath_SlowResponse_ReturnsAtDeadline()
{
    using var responder = StartHttpResponder(200, delayMs: 5000);
    var started = Stopwatch.StartNew();
    var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 300, "/health");
    Assert.False(result.Satisfied);
    Assert.True(started.Elapsed < TimeSpan.FromSeconds(2));
}
```

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait"`
Expected: FAIL on the health tests (currently `healthPath` is ignored, so 500 and slow cases wrongly report satisfied or overrun).

- [ ] **Step 3: Implement**

- Normalize `healthPath`: null/blank -> no health check; otherwise ensure a leading `/`.
- After a port's TCP probe succeeds, issue `GET` with an `HttpClient` created once per `WaitAsync` call (disposed at the end), `Timeout` = 2 s, but bound each attempt by the remaining deadline with a linked `CancellationTokenSource` (`CancelAfter(Math.Min(2000, remaining))`) so the HTTP read can never overrun the overall timeout.
- 2xx -> ready. Non-2xx -> not ready, `lastError = $"HTTP {(int)statusCode}"`. Timeout/`HttpRequestException` -> not ready, `lastError` from the exception, log at DEBUG via the injected logger, keep polling.
- A pre-cancelled caller token still throws `OperationCanceledException`; the per-attempt timeout is not a caller cancellation.

- [ ] **Step 4: Run to verify green**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait"`
Expected: PASS.

- [ ] **Step 5: Report**

Report files changed and `git status --short`. Do not stage.

---

### Task 3: Server instructions and final verification

**Files:**
- Modify: `src/backend/Eling.Backend/Mcp/ServerInstructions.cs` (one line after the `shell_execute` entry)
- Test: `tests/Eling.Backend.Tests/PortWaitToolTests.cs`

**Interfaces:**
- Produces: `ServerInstructions.Default` mentions `port_wait` and its contract.

- [ ] **Step 1: Write failing test**

```csharp
[Fact]
public void ServerInstructions_MentionPortWait()
{
    Assert.Contains("port_wait", ServerInstructions.Default, StringComparison.Ordinal);
}
```

- [ ] **Step 2: Run to verify red**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait"`
Expected: FAIL.

- [ ] **Step 3: Add the instruction line**

`"`port_wait` waits until one or more local ports accept connections - `mode` `all` (default) or `any`, always bounded by `timeoutMs`, with an optional `healthPath` that requires HTTP 2xx from that path. Use it after starting a service instead of a fixed sleep."`

- [ ] **Step 4: Run the targeted suites**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~PortWait|FullyQualifiedName~ToolCatalogTests"`
Expected: PASS.

- [ ] **Step 5: Report**

Report files changed and `git status --short`. Do not stage.

---

## Self-review notes

- Spec §3 contract: Task 1 pins ports validation/dedupe, mode all/any, timeout clamp and cancellation; Task 2 pins `healthPath`.
- Spec §4 semantics: Task 1 pins the 250 ms poll, deadline-before-probe/delay, and timeout as a normal result; no process is touched anywhere.
- Spec §5 result: Task 1 pins `PortWaitEntry`/`PortWaitResult` fields and input order; `lastError` is asserted in Tasks 1 and 2.
- Spec §6 placement: Task 1 adds the catalog entry and attribute; Task 3 adds the instruction line.
- Spec §8 tests: every listed case maps to Task 1 or 2; `ToolCatalogTests` covers catalog membership.
- Review Focus: IPv6-only (Task 1), health 500/slow (Task 2), timeout below one probe cycle (Tasks 1 and 2), cancellation (Task 1), any-mode fallback (Task 1).
- No commit steps are executable without a separate user request, matching the shared-checkout policy.
