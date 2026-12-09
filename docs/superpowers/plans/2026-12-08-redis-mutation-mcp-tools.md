# Redis Mutation MCP Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give agents three dashboard-approved MCP tools - `redis_set`, `redis_expire`, `redis_delete` - that mutate one Redis key at a time.

**Architecture:** A new Core mutation service owns the pipeline (guards, permission checks, approval gate, execute, audit, cache eviction) behind a thin `IRedisCommandRunner` seam over the existing Redis pool. Three thin MCP tools expose it. Approval reuses the shared tool-approval store from the SQL write design; requests carry `kind=redis` and grants name `redis.set` / `redis.expire` / `redis.delete`.

**Tech Stack:** C# / .NET, xUnit, StackExchange.Redis, ASP.NET Core minimal APIs, Next.js dashboard (TypeScript).

**Spec:** `docs/superpowers/specs/2026-12-08-redis-mutation-mcp-tools-design.md`

## Precondition

The shared tool-approval store (queue file, gate, grants, `/api/db-approvals`, Approvals page) is delivered by the SQL write plan or an extracted store plan. It does **not** exist in the repo today. Tasks 1-4 run now; tasks 5-8 need the store. The contract this plan consumes:

- a request model with a `kind` discriminator and a JSON payload,
- a request-and-wait API that returns approved / denied / expired and the approval kind (`manual` or `auto`),
- grants scoped to one connection with a set of operation names and an expiry,
- a dashboard Approvals page and the `/api/db-approvals` routes.

If the store's final names differ, keep the behavior below and rename only the call sites in `SharedRedisApprovalGate`.

## Global Constraints

- Key: not blank, at most 1024 UTF-8 bytes. Value: at most 64 KB UTF-8. `ttlSeconds`, when given: at least 1.
- `database` is 0-15 through `RedisDatabaseIndex`.
- Only standalone Redis; cluster and sentinel are refused with `RedisRequirement.StandaloneOnly`.
- `ReadOnly` connections never mutate. Each operation also needs its own connection flag.
- A grant covers only the operations it names; all three operations, `delete` included, are grantable (user decision). `Production` connections get no grant.
- Never a prefix, pattern or multi-key operation; `FLUSHDB`/`FLUSHALL` are unreachable.
- Values are never written to the audit trail. No credentials in parameters, outputs or errors.
- No tuples in `Eling.Backend` (`CodeOrganizationConventionTests`). Every `catch` logs.
- Run only the tests that touch changed files (standing rule). Update `CHANGELOG.md` in every commit set.

## Review Focus

1. `redis_set` over an existing non-string key - a person expects it to refuse, not to replace a hash with a string. (Task 2)
2. A grant opened for `set`, then a `delete` - the delete must still wait. (Task 7, plus the store's own tests)
3. The key vanishing between approval and execution of `delete` - a person expects `applied: false`, not a tool error. (Task 4)
4. A timeout after the command was sent - a person expects `unknown`, not a blind retry. (Task 2)
5. A cached `redis_inspect` answer after a mutation - a person expects the next read to show the new state. (Tasks 2-4)

---

### Task 1: Redis operation permission flags on the connection

**Files:**
- Modify: `src/backend/Eling.Core/Database/DatabaseConnection.cs`
- Modify: `src/backend/Eling.Backend/Dtos/DatabaseDtos.cs:8-45`
- Modify: `src/backend/Eling.Backend/Endpoints/DatabaseEndpoints.cs` (create/update handlers and `ToView`)
- Modify: `src/backend/Eling.Backend/Mcp/Tools/DatabaseListConnectionsTool.cs:45-46`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/databases/components/connection-form/ConnectionForm.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/databases/components/connection-form/ConnectionFormFields.tsx`
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/databases/Databases.tsx` (edit state wiring)
- Test: `tests/Eling.Core.Tests/RedisConnectionPermissionsTests.cs`

**Interfaces:**
- Produces: `DatabaseConnection.AllowRedisSet`, `.AllowRedisExpire`, `.AllowRedisDelete` (`bool`, default `false`), set in `Create(...)` by optional parameters after `requireApprovalForMutations`.
- Produces: `DatabaseConnectionView` and the create/update request DTOs gain the same three nullable-or-defaulted fields.

- [ ] **Step 1: Write the failing tests**

```csharp
public sealed class RedisConnectionPermissionsTests
{
    [Fact]
    public void Create_Defaults_AllThree_To_False() { /* conn.AllowRedisSet/Expire/Delete all false */ }

    [Fact]
    public void Create_Carries_The_Three_Flags() { /* Create(..., allowRedisSet: true, allowRedisExpire: false, allowRedisDelete: true) round-trips */ }

    [Fact]
    public void JsonStore_RoundTrips_The_Flags_And_Old_Files_Default_To_False() { /* write with JsonDatabaseConnectionStore, read back; a JSON file without the fields reads false */ }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~RedisConnectionPermissionsTests"`
Expected: FAIL - `Create` has no `allowRedisSet` parameter.

- [ ] **Step 3: Add the fields**

Add the three `bool` members to the record (after `RequireApprovalForMutations`), optional parameters to `Create`, and carry them through the DTOs, the endpoint handlers, `ToView` and the `db_list_connections` view. In the dashboard form show a "Redis operations" checkbox group only when `provider === "Redis"`; wire it to the edit state in `Databases.tsx` like `allowAgentMutations`.

- [ ] **Step 4: Run tests to verify they pass**

Run: same as Step 2. Expected: PASS.
Also run: `pnpm --filter eling-dashboard exec tsc --noEmit`.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Database/DatabaseConnection.cs src/backend/Eling.Backend src/frontend/Eling.Dashboard/src/app/dashboard/databases tests/Eling.Core.Tests/RedisConnectionPermissionsTests.cs CHANGELOG.md
git commit -m "feat(db): add per-operation Redis mutation permissions to connections"
```

---

### Task 2: Command runner seam, result vocabulary and the `redis_set` pipeline

**Files:**
- Create: `src/backend/Eling.Core/Database/IRedisCommandRunner.cs`
- Create: `src/backend/Eling.Core/Database/StackExchangeRedisCommandRunner.cs`
- Create: `src/backend/Eling.Core/Database/RedisMutationResult.cs`
- Create: `src/backend/Eling.Core/Database/RedisApproval.cs`
- Create: `src/backend/Eling.Core/Database/IRedisApprovalGate.cs`
- Create: `src/backend/Eling.Core/Database/IRedisKeyMutationService.cs`
- Create: `src/backend/Eling.Core/Database/RedisKeyMutationService.cs`
- Modify: `src/backend/Eling.Core/Database/DatabaseAuditActions.cs` (add `RedisSet = "redis_set"`, `RedisExpire = "redis_expire"`)
- Test: `tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs`

**Interfaces:**
- Produces: `RedisMutationResult(RedisMutationStatus Status, bool Applied, string? Approval, string Message)` and `enum RedisMutationStatus { Executed, Refused, Denied, Expired, Failed, Unknown }`.
- Produces: `IRedisCommandRunner` with `SetAsync(DatabaseConnection, RedisDatabaseIndex, string key, string value, int? ttlSeconds, CancellationToken)`, `ExpireAsync(...) -> Task<bool>`, `PersistAsync(...) -> Task<bool>`, `DeleteAsync(...) -> Task<bool>`, `TypeAsync(...) -> Task<RedisType>`, `TtlSecondsAsync(...) -> Task<long>`.
- Produces: `RedisApprovalRequest(string Operation, string ConnectionId, string ConnectionName, DatabaseEnvironment Environment, RedisDatabaseIndex Database, string Key, string? ValuePreview, int? TtlSeconds, bool Persist, string Reason)`; `RedisApprovalOutcome(bool Approved, bool Auto, bool Expired)`; `IRedisApprovalGate.RequestAsync(RedisApprovalRequest, CancellationToken) -> Task<RedisApprovalOutcome>`; constants `RedisApprovalOperations.Set/Expire/Delete = "redis.set"/"redis.expire"/"redis.delete"`.
- Produces: `IRedisKeyMutationService.SetAsync(DatabaseConnection, RedisDatabaseIndex, string key, string value, int? ttlSeconds, string reason, CancellationToken) -> Task<RedisMutationResult>`.
- Consumes: `IRedisConnectionPool.GetAsync`, `IRedisReadCache.RemoveKey`, `IDatabaseConnectionStore.FindAsync`, `IAuditLogger.RecordAsync`, `RedisDatabaseIndex`, `RedisRequirement`.

- [ ] **Step 1: Write the failing tests** in `RedisKeyMutationServiceTests` (hand-written fakes: `FakeRunner`, `FakeGate`, `FakeCache`, `FakeStore`, `FakeAudit`):

```csharp
[Fact] public async Task Set_Refuses_Blank_Key()            // Status Refused, Message "key must not be blank", runner records nothing
[Fact] public async Task Set_Refuses_Key_Over_1024_Bytes()   // Message contains "1024"
[Fact] public async Task Set_Refuses_Value_Over_64KB()       // Message contains "65536"
[Fact] public async Task Set_Refuses_Ttl_Below_One()         // Message "ttlSeconds must be at least 1"
[Fact] public async Task Set_Refuses_ReadOnly_Connection()   // Message "mutations are not allowed on a read-only connection"
[Fact] public async Task Set_Refuses_When_Set_Flag_Off()     // Message contains "not allowed"; other two flags on does not help
[Fact] public async Task Set_Refuses_NonString_Existing_Key()// type Hash -> Refused, Message contains "hash"
[Fact] public async Task Set_Writes_Value_With_Ttl()         // runner got ("k","v",60); Status Executed, Applied true, Approval "manual"; cache.RemoveKey called
[Fact] public async Task Set_Without_Ttl_Writes_Plain_Set()
[Fact] public async Task Set_Denied_Never_Writes()           // gate returns denied -> Status Denied, runner records nothing
[Fact] public async Task Set_Expired_Returns_Expired()
[Fact] public async Task Set_Flag_Turned_Off_During_Approval_Refuses_And_Never_Writes() // store returns flag-off on re-read
[Fact] public async Task Set_Timeout_After_Send_Returns_Unknown() // runner throws RedisTimeoutException; Message contains "redis_inspect"
[Fact] public async Task Set_Connection_Failure_Returns_Failed() // runner throws RedisConnectionException
[Fact] public async Task Set_Writes_One_Audit_Entry_With_Key_But_No_Value()
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Core.Tests/Eling.Core.Tests.csproj --filter "FullyQualifiedName~RedisKeyMutationServiceTests"`
Expected: FAIL - `RedisKeyMutationService` does not exist.

- [ ] **Step 3: Implement**

`SetAsync` runs, in order: key/value/ttl guards -> provider check (`RedisRequirement.NotRedis(connection, "key mutation")`) -> read-only check -> flag check -> existing-type check -> gate -> re-read connection from `IDatabaseConnectionStore` and repeat the provider/read-only/flag checks -> execute -> `cache.RemoveKey` -> audit -> result. `StackExchangeRedisCommandRunner` wraps `IRedisConnectionPool.GetAsync`, resolves the server, applies the existing standalone check, and calls `GetDatabase(db.Value)`.

- [ ] **Step 4: Run tests to verify they pass**

Run: same as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Database tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs CHANGELOG.md
git commit -m "feat(redis): add mutation result vocabulary and the redis_set pipeline"
```

---

### Task 3: The `redis_expire` pipeline

**Files:**
- Modify: `src/backend/Eling.Core/Database/IRedisKeyMutationService.cs`
- Modify: `src/backend/Eling.Core/Database/RedisKeyMutationService.cs`
- Test: `tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs`

**Interfaces:**
- Produces: `ExpireAsync(DatabaseConnection, RedisDatabaseIndex, string key, int? ttlSeconds, bool persist, string reason, CancellationToken) -> Task<RedisMutationResult>`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Expire_Refuses_When_Neither_Ttl_Nor_Persist()   // Message "give exactly one of ttlSeconds or persist"
[Fact] public async Task Expire_Refuses_When_Both_Ttl_And_Persist()
[Fact] public async Task Expire_Uses_Expire_Command_When_Ttl_Given()      // runner.ExpireAsync("k", 60) recorded
[Fact] public async Task Expire_Uses_Persist_Command_When_Persist()       // runner.PersistAsync("k") recorded
[Fact] public async Task Expire_On_Missing_Key_Returns_Executed_Not_Applied() // runner returns false -> Applied false
[Fact] public async Task Expire_Evicts_Cached_Key()
[Fact] public async Task Expire_Timeout_After_Send_Returns_Unknown()
```

- [ ] **Step 2: Run tests to verify they fail** - same command as Task 2; FAIL: no `ExpireAsync`.

- [ ] **Step 3: Implement** `ExpireAsync` with the same guard/gate/execute/cache/audit shape, using `AllowRedisExpire` and the `redis.expire` approval operation.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Database tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs CHANGELOG.md
git commit -m "feat(redis): add the redis_expire pipeline"
```

---

### Task 4: The `redis_delete` pipeline

**Files:**
- Modify: `src/backend/Eling.Core/Database/IRedisKeyMutationService.cs`
- Modify: `src/backend/Eling.Core/Database/RedisKeyMutationService.cs`
- Test: `tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs`

**Interfaces:**
- Produces: `DeleteAsync(DatabaseConnection, RedisDatabaseIndex, string key, string reason, CancellationToken) -> Task<RedisMutationResult>`.
- Consumes: `IRedisKeyReadService.InspectAsync` to build the approval card's capped preview.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Delete_Missing_Key_Skips_Approval()          // type None -> Executed, Applied false, gate.Calls == 0
[Fact] public async Task Delete_Existing_Key_Asks_Then_Deletes()       // gate called with Type/Ttl, runner.DeleteAsync recorded, Applied true
[Fact] public async Task Delete_Key_Vanished_After_Approval_Returns_Not_Applied() // runner.DeleteAsync returns false
[Fact] public async Task Delete_Needs_Delete_Flag_Even_When_Grant_Active()
[Fact] public async Task Delete_Card_Carries_Type_Ttl_And_Capped_Preview() // preview trimmed to 1 KB
[Fact] public async Task Delete_Evicts_Cached_Key()
```

- [ ] **Step 2: Run tests to verify they fail** - same command; FAIL: no `DeleteAsync`.

- [ ] **Step 3: Implement** `DeleteAsync`: guards -> flag `AllowRedisDelete` -> `TypeAsync` probe (None -> `Executed(false)`, no gate) -> request `redis.delete` approval with type, TTL and the 1 KB-capped preview -> re-check -> `DeleteAsync` -> evict -> audit.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Core/Database tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs CHANGELOG.md
git commit -m "feat(redis): add the redis_delete pipeline"
```

---

### Task 5: Bind the approval gate to the shared store

**Files:**
- Create: `src/backend/Eling.Backend/Approval/SharedRedisApprovalGate.cs`
- Test: covered by the store's own tests plus the manual end-to-end run; the Redis service tests use the fake gate.

**Interfaces:**
- Consumes: the shared approval store's request model and request-and-wait API (Precondition).
- Produces: `SharedRedisApprovalGate : IRedisApprovalGate`, registered in `McpHostBuilder`.

- [ ] **Step 1: Implement the adapter** - map `RedisApprovalRequest` to a store request with `kind=redis`, `operation`, connection fields, key, value preview, TTL, persist flag and reason; pass `redis.set`/`redis.expire`/`redis.delete` as the operation name so grants match exactly; map the store outcome to `RedisApprovalOutcome(approved, auto, expired)`.
- [ ] **Step 2: Register it** in `src/backend/Eling.Backend/Bootstrap/McpHostBuilder.cs` next to `IRedisKeyReadService`.
- [ ] **Step 3: Build** `dotnet build src/backend/Eling.Backend/Eling.Backend.csproj`. Expected: success.
- [ ] **Step 4: Commit**

```bash
git add src/backend/Eling.Backend/Approval src/backend/Eling.Backend/Bootstrap/McpHostBuilder.cs CHANGELOG.md
git commit -m "feat(redis): bind the Redis approval gate to the shared approval store"
```

---

### Task 6: The three MCP tools, catalog and instructions

**Files:**
- Create: `src/backend/Eling.Backend/Mcp/Tools/RedisSetTool.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/RedisExpireTool.cs`
- Create: `src/backend/Eling.Backend/Mcp/Tools/RedisDeleteTool.cs`
- Modify: `src/backend/Eling.Backend/Tools/ToolCatalog.cs` (database group)
- Modify: `src/backend/Eling.Backend/Mcp/ServerInstructions.cs` (Databases & Redis paragraph)
- Modify: `src/backend/Eling.Backend/Bootstrap/McpHostBuilder.cs` (register `IRedisKeyMutationService`)
- Test: `tests/Eling.Backend.Tests/Mcp/RedisMutationToolsTests.cs`

**Interfaces:**
- Produces: `redis_set(connectionId, key, value, reason, database = 0, ttlSeconds = null)`, `redis_expire(connectionId, key, reason, database = 0, ttlSeconds = null, persist = false)`, `redis_delete(connectionId, key, reason, database = 0)`, each returning `RedisMutationResult`.

- [ ] **Step 1: Write the failing tests** with a fake service and a fake connection store:

```csharp
[Fact] public async Task Set_Unknown_Connection_Throws_NotFound()      // "connection not found"
[Fact] public async Task Set_NonRedis_Connection_Throws_Policy()       // RedisRequirement.NotRedis message
[Fact] public async Task Set_Bad_Database_Index_Throws()               // RedisDatabaseIndex.Refusal
[Fact] public async Task Set_Passes_Parsed_Arguments_To_Service()
[Fact] public async Task Expire_Passes_Ttl_And_Persist()
[Fact] public async Task Delete_Passes_Key_And_Reason()
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~RedisMutationToolsTests"`
Expected: FAIL - the tool classes do not exist.

- [ ] **Step 3: Implement** the three tool classes in the shape of `RedisInspectTool` (store lookup, `RedisRequirement.NotRedis`, `RedisDatabaseIndex.TryCreate`, call the service, keep the existing catch ladder). Add them to `ToolCatalog`, and extend the server instructions with: the three names, that every call needs approval (or an auto-allow window), that `delete` can be granted too, and that an agent must never approve its own request or call dashboard mutation routes. Each `[Description]` states its limits (key and value caps, `ttlSeconds` >= 1), that a plain SET without a TTL clears an existing expiry, and that a missing key makes expire/delete return `applied` false.

- [ ] **Step 4: Run tests to verify they pass** - same command; PASS. Also run `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~ToolCatalogTests"`.

- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Backend tests/Eling.Backend.Tests/Mcp/RedisMutationToolsTests.cs CHANGELOG.md
git commit -m "feat(redis): expose redis_set, redis_expire and redis_delete MCP tools"
```

---

### Task 7: Approval routes and relay for Redis requests

**Files:**
- Modify: the shared approval route file from the store plan (`/api/db-approvals` list/approve/grant handlers)
- Test: the store plan's route test file, extended with Redis cases

**Interfaces:**
- Consumes: `RedisApprovalOperations` constants, the store request model.

- [ ] **Step 1: Write failing tests** for: the list returns a Redis request with its fields; approve with `autoAllow.operations = ["redis.delete"]` succeeds; a grant naming an operation the connection does not permit is refused; `Production` grant is refused.
- [ ] **Step 2: Run them** - `dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter "FullyQualifiedName~DbApproval"` - FAIL.
- [ ] **Step 3: Implement** the Redis kind in the list response and accept the three Redis operation names in grant creation.
- [ ] **Step 4: Run again** - PASS.
- [ ] **Step 5: Commit**

```bash
git add src/backend/Eling.Backend tests/Eling.Backend.Tests CHANGELOG.md
git commit -m "feat(redis): carry Redis requests and grants through the approval routes"
```

---

### Task 8: Dashboard surfaces

**Files:**
- Modify: the Approvals page from the store plan (Redis request card, grant controls)
- Modify: `src/frontend/Eling.Dashboard/src/app/dashboard/databases/components/connection-form/ConnectionFormFields.tsx` (Redis operations group; done in Task 1, verified here)
- Test: `src/frontend/Eling.Dashboard/src/app/dashboard/approvals/RedisApprovalCard.test.tsx` (new, colocated with the page)

- [ ] **Step 1: Write a failing component test** for the Redis card: shows operation, key, database, connection, environment and reason; `delete` is visually distinct; the auto-allow control is hidden for `Production`; a value preview is shown only for `set`.
- [ ] **Step 2: Run it** - `pnpm --filter eling-dashboard exec vitest run RedisApprovalCard` - FAIL.
- [ ] **Step 3: Implement** the card and grant controls against `/api/db-approvals`.
- [ ] **Step 4: Run** the vitest command - PASS - then `pnpm --filter eling-dashboard exec tsc --noEmit`.
- [ ] **Step 5: Manual end-to-end** against a disposable local Redis: approve, deny, timeout, auto-allow for `set` and for `delete`, revoke. Never a shared instance.
- [ ] **Step 6: Commit**

```bash
git add src/frontend/Eling.Dashboard/src/app/dashboard/approvals src/frontend/Eling.Dashboard/src/app/dashboard/databases CHANGELOG.md
git commit -m "feat(dashboard): approve Redis mutations and manage Redis auto-allow grants"
```


## Execution notes (2026-12-09)

- Precondition met: the shared approval store was implemented in this session (`docs/superpowers/plans/2026-12-08-shared-tool-approval-store.md`, Tasks S1-S5).
- Task 7 is delivered by the store plan: `/api/db-approvals` is generic over the request kind and the operation name (its tests already grant `redis.delete`), and the dashboard polls every 2 seconds instead of using the coordinator relay (store plan ruling).
- Task 8 is delivered by Task 1 (connection form Redis operations group) and the store plan's S5 (Redis request card, grant controls, sidebar badge).
