# Shared Tool Approval Store Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** One machine-shared approval queue for agent tool calls: an agent's process files a request, waits, and a person approves or denies it in the dashboard; temporary grants cover named operations.

**Architecture:** A JSON document in the central Eling directory, guarded by a cross-process lock and written by atomic replace (the commit-lease store pattern). Core owns the models, the store and the gate; the backend exposes REST routes; the dashboard page polls them. Redis mutation tools (`docs/superpowers/plans/2026-12-08-redis-mutation-mcp-tools.md`) and the SQL write tools consume the same store through their own request kinds.

**Tech Stack:** C# / .NET 10, xUnit, System.Text.Json, ASP.NET Core minimal APIs, Next.js dashboard (TypeScript).

**Spec:** `docs/superpowers/specs/2026-12-01-db-write-mcp-tools-design.md` (§ Approval queue, Auto-allow, REST routes, Dashboard, Audit) and `docs/superpowers/specs/2026-12-08-redis-mutation-mcp-tools-design.md` (§ Approval queue).

## Global Constraints

- One machine-shared file in the central Eling directory, written under a cross-process mutex with atomic replace; a reader never sees a half-written document.
- Wait limit: 50 seconds by default, settable 10-300; read at the start of each call.
- Request states: `pending` -> `approved` -> `executing` -> `done`, or `pending` -> `denied` / `expired`. Only the process that created a request may claim it.
- The waiting process heartbeats. A request with a stale heartbeat is expired and cannot be approved.
- Grants: one per connection, a set of operation names, one expiry; revocable; expired grants have no effect.
- Finished requests are removed after 24 hours.
- The file holds no credentials and no tool values beyond the capped preview the requester supplies (1 KB).
- No tuples in `Eling.Backend` (`CodeOrganizationConventionTests`). Every `catch` logs.
- Run only the tests that touch changed files. Update `CHANGELOG.md` in every commit set.

## Review Focus

1. Two processes filing requests at once - a person expects neither request lost nor the file corrupted. (S2)
2. Approve racing expiry - an approval that loses the race must be rejected, never applied late. (S2, S3)
3. A request whose caller died (stale heartbeat) - it must be impossible to approve. (S2)
4. A grant naming an operation the connection does not permit - it must have no effect. (S2, S4)
5. Cancellation while waiting - the request must be expired, not left pending forever. (S3)

---

### Task S1: Approval vocabulary, models and settings

**Files:**
- Create: `src/backend/Eling.Core/Approval/ToolApprovalStatus.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalKind.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalRequest.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalGrant.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalSettings.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalOutcome.cs`
- Test: `tests/Eling.Core.Tests/ToolApprovalModelsTests.cs`

**Interfaces:**
- Produces: `ToolApprovalStatus` constants `Pending/Approved/Executing/Done/Denied/Expired` (string).
- Produces: `ToolApprovalKind` constants `Sql = "sql"`, `Redis = "redis"`.
- Produces: `ToolApprovalRequest(string Id, string Kind, string Operation, string ConnectionId, string ConnectionName, DatabaseEnvironment Environment, string Reason, string Payload, string Status, DateTimeOffset CreatedAt, DateTimeOffset HeartbeatAt, DateTimeOffset? DecidedAt, string? Approval)`.
- Produces: `ToolApprovalGrant(string ConnectionId, IReadOnlyList<string> Operations, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt)` with `bool Covers(string operation, DateTimeOffset now)`.
- Produces: `ToolApprovalSettings(int WaitSeconds)` with `const int Default = 50, Min = 10, Max = 300` and `static bool TryCreate(int, out ToolApprovalSettings, out string? refusal)`.
- Produces: `ToolApprovalOutcome(bool Approved, bool Auto, bool Expired, string Message)`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Settings_Default_Is_50_And_Out_Of_Range_Is_Refused()   // 9 -> refusal mentions 10-300; 301 -> refusal
[Fact] Grant_Covers_Only_Named_Unexpired_Operations()          // names ["redis.set"], covers set at t0, not delete, not after ExpiresAt
[Fact] Request_RoundTrips_As_Json()                            // camelCase, payload with a 1 KB preview survives
[Fact] Outcome_Defaults()                                      // Approved true -> Auto false unless set
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~ToolApprovalModelsTests"`
Expected: FAIL - the types do not exist.

- [ ] **Step 3: Implement** the types as one member per line, following `RedisApproval.cs`.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Approval tests/Eling.Core.Tests/ToolApprovalModelsTests.cs CHANGELOG.md
git commit -m "feat(approval): add shared tool-approval models and settings"
```

---

### Task S2: The file-backed approval store

**Files:**
- Create: `src/backend/Eling.Core/Approval/IToolApprovalStore.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalStore.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalDocument.cs` (the on-disk shape: Requests, Grants, Settings)
- Test: `tests/Eling.Core.Tests/ToolApprovalStoreTests.cs`

**Interfaces:**
- Consumes: everything from S1, `CacheFileLock` (`src/backend/Eling.Core/Database/CacheFileLock.cs`) or the commit-lease store's locking pattern, `TimeProvider`.
- Produces: `IToolApprovalStore` with `ToolApprovalRequest Create(ToolApprovalRequest request)`, `ToolApprovalRequest? Find(string id)`, `IReadOnlyList<ToolApprovalRequest> Pending()`, `void Heartbeat(string id)`, `bool Decide(string id, bool approve, string? approval)`, `bool Claim(string id)`, `void Complete(string id)`, `void Expire(string id)`, `ToolApprovalGrant? GrantFor(string connectionId)`, `void SaveGrant(ToolApprovalGrant grant)`, `bool RevokeGrant(string connectionId)`, `ToolApprovalSettings Settings()`, `void SaveSettings(ToolApprovalSettings settings)`, `void Cleanup(DateTimeOffset now)`.
- Produces: `ToolApprovalStore(string directory, TimeProvider timeProvider)`; the file is `<directory>/db-approvals.json`, the lock `<file>.lock`.
- Consumes the staleness rule: `static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15)`; `Decide` on a stale pending request expires it and returns false.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Create_Persists_Across_Instances()                        // new store on the same dir sees the request
[Fact] Decide_Approve_Only_From_Pending_And_Sets_DecidedAt()
[Fact] Decide_Rejects_A_Stale_Heartbeat()                        // heartbeat 16s old -> expired, approve false
[Fact] Claim_Only_From_Approved_And_Once()
[Fact] Expire_Leaves_A_Record_That_Cannot_Be_Approved()
[Fact] Concurrent_Writers_Leave_Every_Request()                  // 8 tasks x 5 creates through separate store instances -> 40 requests, valid JSON
[Fact] Cleanup_Removes_Finished_Requests_Older_Than_24h()
[Fact] Grant_Save_Replaces_Per_Connection_And_Revoke_Removes()
[Fact] Settings_Default_When_File_Missing_And_RoundTrip()
[Fact] A_Corrupt_File_Is_Reported_And_Not_Overwritten_Silently()  // invalid JSON -> throws with the path
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~ToolApprovalStoreTests"`
Expected: FAIL - `ToolApprovalStore` does not exist.

- [ ] **Step 3: Implement** the store: every operation takes the lock, reads the document, applies one transition, and atomically replaces the file; a read without the lock is allowed only for a whole-file read. Use `TimeProvider` everywhere.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Approval tests/Eling.Core.Tests/ToolApprovalStoreTests.cs CHANGELOG.md
git commit -m "feat(approval): add the shared file-backed approval store"
```

---

### Task S3: The approval gate

**Files:**
- Create: `src/backend/Eling.Core/Approval/IToolApprovalGate.cs`
- Create: `src/backend/Eling.Core/Approval/ToolApprovalGate.cs`
- Test: `tests/Eling.Core.Tests/ToolApprovalGateTests.cs`

**Interfaces:**
- Consumes: `IToolApprovalStore`, `TimeProvider`.
- Produces: `Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)` with constructor `ToolApprovalGate(IToolApprovalStore store, TimeProvider time, TimeSpan? poll = null)`.
- Behavior: a grant on the request's connection covering the operation returns `Approved(auto: true)` and writes no request. Otherwise create, then poll: heartbeat, read status; approved + claim -> `Approved(false)`; denied -> denied; stale or wait exceeded -> expire + `Expired`; cancellation -> expire, then rethrow.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] Grant_Covering_The_Operation_Approves_Without_A_Request()
[Fact] Grant_For_Another_Operation_Still_Asks()
[Fact] Approved_Request_Returns_Manual_Approval()
[Fact] Denied_Request_Returns_Denied()
[Fact] Wait_Exceeded_Expires_The_Request()
[Fact] Cancellation_Expires_The_Request_Then_Throws()
```

Use a fake store and a manual `TimeProvider` so no test sleeps.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~ToolApprovalGateTests"`
Expected: FAIL - the gate does not exist.

- [ ] **Step 3: Implement** the gate with an injectable poll interval (default 400 ms) and the wait limit read from the store settings at call start.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Approval tests/Eling.Core.Tests/ToolApprovalGateTests.cs CHANGELOG.md
git commit -m "feat(approval): add the waiting approval gate"
```

---

### Task S4: Approval REST routes

**Files:**
- Create: `src/backend/Eling.Backend/Endpoints/ToolApprovalEndpoints.cs`
- Modify: `src/backend/Eling.Backend/Bootstrap/DashboardServices.cs` (register store and gate)
- Modify: `src/backend/Eling.Backend/Bootstrap/McpHostBuilder.cs` (register store and gate)
- Test: `tests/Eling.Backend.Tests/Approval/ToolApprovalEndpointsTests.cs`

**Interfaces:**
- Consumes: `IToolApprovalStore`, `IDatabaseConnectionStore`.
- Produces: `GET /api/db-approvals` -> `{ requests, grants, settings }`; `POST /api/db-approvals/{id}/approve` body `{ autoAllow: { minutes, operations } }` optional; `POST /api/db-approvals/{id}/deny`; `PUT /api/db-approvals/grants/{connectionId}` body `{ minutes, operations }`; `DELETE /api/db-approvals/grants/{connectionId}`; `GET`/`PUT /api/db-approvals/settings` body `{ waitSeconds }`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] List_Returns_Pending_Requests_And_Grants()
[Fact] Approve_Marks_The_Request_Approved()
[Fact] Approve_With_AutoAllow_Creates_A_Grant_For_The_Named_Operations()   // includes redis.delete
[Fact] AutoAllow_For_An_Operation_The_Connection_Does_Not_Permit_Is_Refused()
[Fact] AutoAllow_On_A_Production_Connection_Is_Refused()
[Fact] Grant_With_No_Operations_Is_Refused()
[Fact] Settings_Out_Of_Range_Is_Refused()
[Fact] Deny_Marks_The_Request_Denied()
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ToolApprovalEndpointsTests"`
Expected: FAIL - routes 404.

- [ ] **Step 3: Implement** the routes on the dashboard host, with refusals naming the reason. Every decision writes the audit entry.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Backend tests/Eling.Backend.Tests/Approval CHANGELOG.md
git commit -m "feat(approval): expose the shared approval queue over REST"
```

---

### Task S5: The Approvals dashboard page

**Files:**
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/approvals/page.tsx`
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/approvals/approvals-client.ts`
- Create: `src/frontend/Eling.Dashboard/src/app/dashboard/approvals/ApprovalsView.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/components/app-sidebar.tsx` (entry + pending badge)
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/approvals/ApprovalsView.test.tsx`

- [ ] **Step 1: Write the failing component test** - a pending Redis request renders operation, key, connection, environment and reason; a delete is visually distinct; the approve/deny buttons call the client; the grant form offers the three Redis operations for a Redis connection.
- [ ] **Step 2: Run it** - `pnpm --filter eling-dashboard exec vitest run ApprovalsView` - FAIL.
- [ ] **Step 3: Implement** the page (poll every 2 seconds), the client, and the sidebar badge.
- [ ] **Step 4: Run** the vitest command - PASS - then `pnpm --filter eling-dashboard exec tsc --noEmit`.
- [ ] **Step 5: Commit**

```bash
git add src/frontend/Eling.Dashboard/src/app/dashboard/approvals src/frontend/Eling.Dashboard/src/components/app-sidebar.tsx CHANGELOG.md
git commit -m "feat(dashboard): add the tool approvals page"
```
