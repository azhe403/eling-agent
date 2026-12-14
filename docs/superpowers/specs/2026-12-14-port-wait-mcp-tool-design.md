# port_wait MCP Tool Design

> Status: Approved by the user on 2026-12-14. Next step: implementation plan.
> Prior art: inline wait loops in `scripts/publish-global.ps1` (90 s `/health` poll) and `scripts/validate-eling.ps1` (40 x `/health` loop); `DashboardPort.IsLoopbackListening` as the loopback probe.
> Related: `docs/superpowers/specs/2026-11-26-dashboard-owner-lease-design.md` (waiting for a port to become *free* is a different problem, owned by the lease).

## 1. Purpose

Add one read-only MCP tool, `port_wait`, that waits until one or more local TCP
ports accept connections, bounded by a timeout. Agents currently hand-write
this loop (or sleep blindly) whenever they start a dev server or backend and
need to know it is up; one reusable contract removes that duplication and the
"fixed sleep then one attempt" flake class.

`port_kill` is explicitly **not** part of this tool. It is a future plan: a
separate destructive tool that needs its own approval and guardrails.

## 2. Approaches

| Approach | Tradeoff | Verdict |
|---|---|---|
| TCP-connect readiness, optional HTTP health path, one tool with `mode` | Generic for any local service; reuses the existing loopback probe; `all`/`any` differ only in the stop condition, so one contract covers both | **Chosen** |
| HTTP-only readiness (health path required) | Accurate for web servers, useless for Redis, databases and raw TCP ports | Rejected |
| Two tools `port_wait_any` / `port_wait_all` | Duplicated contract, two catalog entries, the agent must choose a tool before it knows the need | Rejected |

Naming follows the existing `<domain>_<action>` convention (`commit_wait`,
`db_query`, `shell_execute`), so `port_wait`, not `wait_port`.

## 3. Contract

```
port_wait(ports: int[],
          mode: "all" | "any" = "all",
          timeoutMs: int = 60000,
          healthPath?: string)
```

- `ports` is required, non-empty, each 1-65535; duplicates are collapsed and
  ports are reported in input order.
- `mode` is case-insensitive; anything other than `all`/`any` is rejected.
- `timeoutMs` is clamped to [100, 600000]. There is no unbounded mode: the
  timeout is the guarantee that the call never waits forever.
- `healthPath` is optional. When set, a port is ready only when the TCP connect
  succeeds **and** an HTTP GET to `http://127.0.0.1:{port}{healthPath}` answers
  2xx - a bound port is not the same as a serving one.
- The MCP `CancellationToken` is honored throughout.

## 4. Semantics

- Readiness probe per port: `DashboardPort.IsLoopbackListening(port)` (IPv4,
  IPv6, listener-inspection fallback), plus the optional HTTP check.
- Poll every 250 ms; each tick probes every pending port.
- `all`: satisfied when every port is ready. `any`: satisfied when at least one
  port is ready.
- The deadline is checked before each probe and before each delay, so the loop
  stops at the deadline instead of running one extra poll.
- On timeout the tool returns a **normal result** with `satisfied: false`, not
  an exception: the per-port status tells the agent what happened and lets it
  decide. This mirrors `commit_wait` returning a red verdict rather than
  throwing.
- No process is started, killed or modified; the tool is pure observation.

## 5. Result

```json
{
  "satisfied": true,
  "mode": "all",
  "timeoutMs": 60000,
  "elapsedMs": 1234,
  "ports": [
    { "port": 4417, "ready": true, "readyAfterMs": 800 },
    { "port": 4427, "ready": false, "lastError": "connection refused" }
  ]
}
```

- `readyAfterMs`: time from call start to the first observation of ready.
- `lastError`: last failure reason (connect refused, HTTP status) for a port
  that never became ready.
- In `any` mode, ports that were ready at the stopping tick report
  `ready: true`; the others report their last observed state.

## 6. Where it lives

- New `src/backend/Eling.Backend/Mcp/Tools/PortWaitTool.cs`
  (`[McpServerToolType]`, `[McpServerTool(Name = "port_wait")]`).
- Catalog entry in `ToolCatalog.DiagnosticsGroup`; `WithToolsFromAssembly()`
  registers it automatically, and `ToolCatalogTests` fails if the catalog and
  the attributes disagree.
- The attribute description carries the full contract; the catalog keeps a
  one-line summary.
- One line in `ServerInstructions` near the shell/diagnostics section.
- Read-only and unprotected: it can be disabled by policy like any tool, but
  needs no approval.

## 7. Non-goals

- No `port_kill` or any process termination in this tool.
- No waiting for a port to become *free* (that is `PortMonitor` / the owner
  lease).
- No remote hosts; loopback only.
- No progress notifications or streaming; the result arrives at completion.

## 8. Tests

Unit tests in `tests/Eling.Backend.Tests/PortWaitToolTests.cs`, using ephemeral
`TcpListener`s so they are hermetic and fast:

- `all`: one already-ready port returns quickly; two ports where the second
  opens after a delay is satisfied.
- `any`: returns as soon as one port is ready while the other stays closed.
- Timeout: a closed ephemeral port with a small timeout returns
  `satisfied: false`, a `lastError`, and `elapsedMs >= timeoutMs`.
- Validation: empty ports, out-of-range port, unknown mode.
- Dedupe: a duplicated port is reported once.
- `healthPath`: a raw TCP HTTP responder answering 200 is ready, 500 is not;
  the wait stays bounded.
- Cancellation: a pre-cancelled token stops promptly.

`ToolCatalogTests` covers catalog membership automatically. Targeted run:

```
dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter PortWait
```
