# Agent Redis Key Mutation Tools with Dashboard Approval Design Specification

- **Date:** 2026-12-08
- **Status:** Approved (2026-12-08)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `Eling.Dashboard`, `Eling.Core.Tests`, `Eling.Backend.Tests`
- **Extends:** `2026-12-01-db-write-mcp-tools-design.md` (shared approval queue, grants, Approvals page), `2026-10-26-db-connection-redis-design.md` (Redis connection surface), `2026-10-27-redis-db-tree-design.md` (key tree reads), `2026-11-09-redis-delete-key-design.md` (dashboard delete)

## 1. Overview & Scope

Agents can read a Redis connection today (`redis_scan`, `redis_inspect`), but they cannot change it: the command console is read-only by whitelist (`RedisCommandSafety`), and the dashboard's single-key and prefix deletes are human-only routes. While debugging, an agent often needs to drop a stale cache key, write a test value, or change a key's TTL - today it has to ask the user to do it in the dashboard. This feature adds three MCP tools, `redis_set`, `redis_expire` and `redis_delete`, each limited to its own operation and to one key. A person approves each request in the dashboard, or any of the three operations can run under a temporary auto-allow window - `delete` included, unlike the SQL write tools.

Below, "mutation" means any of the three tools and "operation" is `set`, `expire` or `delete`.

**Decided by the user:**

- Three operation-specific tools, not one generic mutation tool.
- Approval reuses the mechanism designed for the SQL write tools in `2026-12-01-db-write-mcp-tools-design.md`: one approval queue, one Approvals page, one auto-allow model. The Redis work lands after, or together with, that approval infrastructure.
- Only single-key operations. Prefix delete and `FLUSHDB`/`FLUSHALL` are never reachable through the agent.
- All three Redis operations, `delete` included, can be covered by a temporary auto-allow. The SQL rule that every delete needs its own approval is deliberately not carried over to Redis.

**Design proposals** are marked *(proposal)*. They are the author's calls and are open to correction at review.

**Goals:** an agent can change one Redis key while debugging without the user copying commands into a console, and nothing changes without a person's approval, given per request or per time window.

**Non-goals:** a general Redis console for agents; bulk or keyspace-wide operations; a security boundary against a hostile agent (see §5).

**Anti-goals:** the feature fails, even if it works, if (a) a mutation runs on a read-only connection, or without the approval its operation requires, (b) a grant for one operation lets another operation through, (c) a mutation runs after the agent's call has ended, (d) a cached read still serves the old value after a mutation, or (e) a mutation attempt is not audited.

**Contracts inherited:** no credentials in tool parameters, outputs or errors; `ReadOnly` connections reject every mutation; every attempt is audited; standalone Redis only.

### 1.1 In scope (this phase)

**MCP tools** *(parameter names and limits are proposals)*

- `redis_set(connectionId, key, value, reason, database = 0, ttlSeconds = null)`
- `redis_expire(connectionId, key, reason, database = 0, ttlSeconds = null, persist = false)`
- `redis_delete(connectionId, key, reason, database = 0)`
- `reason` is required on all three and is shown to the approver.
- `database` is validated by `RedisDatabaseIndex` (0-15), like the read tools.
- All three are registered in `ToolCatalog` under the database group, so `tools_policy` can disable each one. The MCP server instructions describe them and say that an agent must not approve its own requests or call the dashboard mutation routes.
- Result: `status` (`executed`, `refused`, `denied`, `expired`, `failed`, `unknown`), `applied` when executed, `approval` (`manual` or `auto`), and a human-readable `message`.
  - `refused` is a policy or argument answer (wrong provider, read-only, flag off, bad range, non-string target); nothing ran.
  - `denied` / `expired`: a person said no, or nobody answered in time; nothing ran.
  - `failed`: the command certainly did not run (for example the connection could not be established).
  - `unknown` *(proposal)*: the command may have run but its reply was lost (a timeout or a broken connection after send). The message says to re-read the key with `redis_inspect` and not to retry blindly.
- Values are never returned by a mutation. The agent reads them back with `redis_inspect`.

**Key and value limits** *(proposal)*

- Key: not blank, at most 1024 bytes of UTF-8.
- Value (`redis_set` only): at most 64 KB of UTF-8, the same cap as the inspect preview.
- `ttlSeconds`, when given: at least 1.
- Anything outside these limits is refused, never truncated.

**Per operation**

`redis_set`:

- A plain `SET key value`, with `EX ttlSeconds` when a TTL is given. No `NX`, `XX`, `KEEPTTL`, `GET` or `IDLE`.
- Without `ttlSeconds` any existing expiry is cleared, exactly as Redis's plain `SET` does. The tool description says so, because it surprises people.
- Refused when the key exists with a non-string type *(proposal)*: plain `SET` would silently replace a hash, list, set or stream with a string. The message tells the agent to `redis_delete` it first, which needs its own approval.

`redis_expire`:

- `EXPIRE key ttlSeconds` when a TTL is given, `PERSIST key` when `persist` is true. Exactly one of the two must be given.
- `applied` is false when the key is missing, or when `PERSIST` finds no expiry.

`redis_delete`:

- `DEL` on one exact key. Never a pattern, prefix or multiple keys. `DeletePrefixAsync` is never reachable from the tools.
- The key is probed before approval *(proposal, the author's call)*: when it is already gone, no approval is requested and the result is `executed` with `applied` false - a person is not asked to delete nothing. When it exists, the card shows its type, TTL and capped preview.
- After approval the key may have vanished in the race; the existing `KeyNotFoundException` from the single-key delete path is translated to `applied` false in the tool, so the dashboard route keeps its 404 behavior unchanged *(proposal)*.
- It runs through the same single-key delete path the dashboard uses, behind its own eligibility and approval; the dashboard's prefix routes are untouched.

**Connection permissions**

- Three stored flags per connection, one per Redis operation, all off by default *(proposal)*: allow agent `set`, `expire`, `delete`.
- They join the per-operation permission model the SQL write design introduces. That design retires `AllowAgentMutations`; a stored legacy value grants nothing.
- Storage shape *(proposal, the author's call)*: three booleans on `DatabaseConnection`, carried through the REST DTOs, the `db_list_connections` view and the connection form, exactly like the two fields there today. The legacy `AllowAgentMutations` and `RequireApprovalForMutations` stay untouched for SQL connections until the SQL design retires them; neither gates Redis.
- `RequireApprovalForMutations` is not consulted *(proposal, mirroring the SQL design)*: a stored "no approval" flag would be a permanent auto-allow. Every mutation asks for approval unless a grant covers it.

**Eligibility** (checked on request, and again immediately before execution)

- The connection exists and is a Redis connection (`RedisRequirement.NotRedis` otherwise).
- The database index is 0-15.
- Environment `ReadOnly` is refused, including during an auto-allow *(proposal)*.
- The connection's flag for the requested operation is on.
- The deployment is standalone; cluster and sentinel are refused with the existing policy message (`RedisRequirement.StandaloneOnly`).
- Then approval: always, except any of `set`/`expire`/`delete` covered by a grant (a grant covers only the operations it names; `Production` connections never get one).
- `Production` connections can be approved per request but cannot get an auto-allow *(proposal, mirroring the SQL design)*.

**Approval queue** (shared with the SQL write tools)

- The same machine-shared file in the central Eling directory, the same states (`pending` -> `approved` -> `executing` -> `done`, or `denied`/`expired`), heartbeat, wait limit (50 seconds by default, adjustable), relay topic `db-approvals`, and Approvals page.
- A request carries a kind discriminator (`sql` or `redis`) and, for Redis: operation, connection id and name, environment, database index, key, a capped value preview for `set`, the TTL for `set`/`expire`, the persist flag, the reason and the requester identity.
- Grants are scoped to one connection and a set of operations chosen from `redis.set`, `redis.expire` and `redis.delete`; an operation is covered only when the grant names it. Durations and revocation follow the SQL design.
- For `redis_delete` the card also shows the key's type, TTL and capped preview, so the approver sees what disappears *(proposal)*.

**REST routes**

- Reuses `/api/db-approvals` from the SQL design. `autoAllow.operations` accepts `redis.set`, `redis.expire` and `redis.delete`. The list response carries the kind and the Redis fields.

**Dashboard**

- The Approvals page lists both kinds. A Redis request shows operation (with `delete` visually distinct), connection, environment, database, key, value preview or TTL, reason and time left. Actions: Deny, Approve once, Approve with auto-allow (hidden for `Production`).
- The connection form on Databases gets a Redis section with the three operation checkboxes, shown for Redis connections.
- Enabling or disabling the tools themselves stays on the Tools page.

**Audit**

- Each entry carries the operation and the key as `Query`; the value is never recorded *(proposal)*.
- The mutation service records one entry per attempt: refused, denied, expired, executed (with `applied` and `manual`/`auto`), failed or unknown. The approval store keeps the request transitions and the grant created/revoked/expired events.
- After an executed mutation the key's read-cache entry is evicted, so a cached inspection cannot survive the change.

**Tests**

- Guards, with a fake `IRedisCommandRunner` (a thin seam over the pool, introduced by the plan): each flag gates only its own operation; read-only refused; non-Redis refused; bad index refused; blank key refused; oversize key and value refused; `redis_set` refuses a non-string existing key; `redis_expire` needs exactly one of TTL/persist; missing key gives `applied` false.
- Approval: a grant for `set` does not cover `expire` or `delete`; a grant naming `delete` covers it; a hand-edited grant naming an operation the connection does not permit has no effect; `Production` gets no grant; approve/expire race.
- Tools: each result status; no value in any output; audit fields for each attempt.
- Routes: approve, deny, grant create/revoke with Redis operations, refusals.
- Dashboard: `tsc --noEmit`, plus a manual end-to-end approve, deny, timeout, auto-allow and revoke against a disposable Redis.
- Integration: manual only, against a disposable local Redis (Docker is not available on the dev machine); never against a shared instance.

### 1.2 Out of scope (this phase)

- Hash, list, set, sorted-set and stream element writes (`HSET`, `LPUSH`, `SADD`, `ZADD`, `XADD`, ...). Only whole-key string writes and key-level TTL/delete are covered; a follow-up design can widen it.
- Prefix or bulk delete, `FLUSHDB`, `FLUSHALL`, `RENAME`, `MOVE`, `COPY`, keyspace selection and every other server-level command.
- Mutations through the command console: it stays read-only.
- Desktop app approval UI; the dashboard is the approval surface.
- Dashboard authentication.
- Redis Cluster and Sentinel.
- Undo or before-images; the user's backups are the recovery path.
- Changing the dashboard's existing Redis delete routes.

## 2. Approaches considered

| Option | How it works | Trade-off |
|---|---|---|
| **A. Three operation-specific tools (picked)** | `redis_set`, `redis_expire`, `redis_delete`, each with typed parameters | Policy per tool is clear and mirrors the SQL write tools; more tools to add when other types are wanted |
| B. One structured tool | `redis_mutate(operation, key, value?, ttl?)` | One name only, but policy must branch inside and the approver sees an ambiguous "mutate" |
| C. One console-like tool | `redis_mutate(command, args)` over a whitelist | Widest surface and hardest to bound; the console's own whitelist exists for this reason |

The user picked A.

| Option | How it works | Trade-off |
|---|---|---|
| **A. Reuse the SQL approval queue (picked)** | Redis requests are another kind in `db-approvals`; one page, one grant model | The Redis work lands after that infrastructure; no second mechanism |
| B. Redis first, minimal gate | Only connection flags + audit until approval exists | Fast, but every mutation, `delete` included, would run with no approval mechanism at all |
| C. Redis first, its own approval store | A small queue just for Redis, merged later | Works now, but two mechanisms to reconcile |

The user picked A.

## 3. Architecture

```text
agent -> redis_set / redis_expire / redis_delete (MCP process)
           eligibility (provider, index, read-only, flag, standalone) - fail -> refused
           grant covers set/expire? - yes -> execute -> audit -> evict cache
                | no
           write pending request -> relay "db-approvals" -> dashboard Approvals page
           wait (heartbeat, progress) <---- shared file ---- approve / deny
           re-check eligibility -> execute -> audit -> evict cache
```

- `Eling.Core/Database`: mutation methods on the Redis key service (or a sibling service), result models, and the Redis audit action names. The pool, the read cache and `EnsureStandalone` are reused.
- `Eling.Backend`: the three MCP tools, the approval request models, and DI in the MCP host.
- `Eling.Dashboard`: the Redis approval cards, grant controls and connection permissions.
- **Left to the builder:** type and file names, the exact preview truncation, the poll interval, and how a lost reply is classified as `unknown`.

## 4. Implementation phases

Precondition *(proposal)*: the shared approval store and Approvals page from `2026-12-01-db-write-mcp-tools-design.md` exist (its phases 2 onward). That infrastructure is not in the repo today, and this plan does not deliver it: it extends it with the `redis` request kind, the Redis grant operations and the Redis cards. Redis work can start as soon as the store is in, without waiting for the SQL statement guard, and end-to-end verification of the Redis tools needs it. If the SQL plan is not started, extracting the approval store into its own small plan is the way to unblock Redis.

| # | Phase | Verification |
|---|---|---|
| 1 | Core mutation methods, guards and result types | Core tests with a fake pool |
| 2 | Connection permission flags, approval request kind, grants | Store and permission tests |
| 3 | The three MCP tools, catalog and instructions | Tool tests |
| 4 | Routes and relay extension | Route tests |
| 5 | Dashboard cards, grant controls, connection form | `tsc --noEmit`; manual end-to-end approve, deny, timeout, auto-allow, revoke |

## 5. Risks and open questions

- **Not a security boundary.** As with the SQL write design, the dashboard is only restricted to localhost, and an agent with shell or HTTP access could call the approve routes or edit the shared file. The gate prevents accidents, not deliberate bypass.
- **Client timeouts.** If a client gives up without cancelling, an approval within the wait limit still runs, which breaks anti-goal (c). The short default makes it unlikely, not impossible.
- **Approval fatigue.** Every mutation asks unless a window is open; that is the cost of never running unattended.
- **Auto-allowed deletes are irreversible.** A grant may cover `delete`, the user's explicit choice for Redis; each delete still needs the connection's flag, is audited with its key, and loses the value with no undo.
- **Value preview on the card.** The value is shown (capped) to the approver, and may be sensitive; it is never written to the audit trail. The dashboard is local only.
- **SET is destructive too.** Overwriting an existing string loses the old value with no undo. The non-string refusal protects collections, not old strings.
- **A check-then-set race.** The non-string refusal is checked before the write; a type change in between is not caught. Making it atomic would need a server-side script, which the command policy denies.
- **Lost replies.** A timeout after the command was sent cannot be told apart from one before, so the result may be `unknown`; the agent is told to re-read, not retry.
- **`PERSIST`/`EXPIRE` on a missing key** returns `applied` false rather than an error, mirroring an update that matched no rows.
- **Sequencing dependency.** The Redis tools cannot be verified end to end until the shared approval store exists, so this work waits on the SQL plan (or on extracting that store). The user chose this order over a second, Redis-only approval mechanism.
