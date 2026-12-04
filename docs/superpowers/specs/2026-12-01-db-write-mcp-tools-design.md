# Agent Data Write Tools with Dashboard Approval Design Specification

- **Date:** 2026-12-01
- **Status:** Proposed (awaiting user review)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `Eling.Dashboard`, `Eling.Core.Tests`, `Eling.Backend.Tests`
- **Extends:** `2026-09-19-eling-db-management-design.md` (§5.4 approval gate), `2026-10-13-db-connection-design.md` (agent visibility boundary, `SqlSafety`), `2026-10-18-db-connection-phase3-mutations.md` (dashboard `/mutate`, environment enforcement)

## 1. Overview & Scope

Agents can currently only read registered databases. This feature adds three MCP tools, `db_insert`, `db_update` and `db_delete`, each limited to its own verb. A person approves each request in the dashboard, or, for `insert` and `update` only, opens a temporary auto-allow window on a connection for a chosen duration. Every `delete` needs its own approval. Below, "write tool" means any of the three and "operation" is `insert`, `update` or `delete`.

**Decided by the user:**

- Scope is the three write tools. Multi-statement transactions are excluded.
- Approval happens in the dashboard. A temporary auto-allow exists, the user picks its duration, and it is scoped to one connection.
- The tool call waits for the decision (§2, option A), 50 seconds by default, adjustable in the dashboard.
- A new request raises a browser notification plus an in-dashboard indicator.
- The approval queue, active auto-allows and the wait limit live on a new `Approvals` dashboard page.
- Each connection permits each operation separately.
- Every `delete` requires its own approval. It can never be auto-allowed.
- A delete on a table referenced with `ON DELETE CASCADE` is refused.
- `INSERT ... SELECT` is allowed under the row limit.
- The existing `/mutate` defects are fixed as separate work (§1.2).
- On every write, the agent must assign the provenance columns the target table has; a request that leaves one out is refused, and Eling writes the values itself.

**Design proposals** are marked *(proposal)*. They are the author's calls and are open to correction at review.

**Goals:** an agent can change data without the user copying SQL around; nothing runs without a person's approval, given per request or per time window.

**Non-goals:** a general mutation tool; a security boundary against a hostile agent (§5).

**Anti-goals:** the feature fails, even if it works, if (a) a write tool can run any statement other than its own verb, or an approval or auto-allow for one operation lets another through, or a `delete` runs without its own approval, (b) a write runs after the agent's call has ended, or (c) a row limit is reported as enforced when the change was in fact committed.

**Contracts inherited:** no credentials appear in tool parameters, outputs or errors; `ReadOnly` connections reject every mutation; every attempt is audited.

### 1.1 In scope (this phase)

**MCP tools** *(parameter names and limits are proposals)*

- `db_insert`, `db_update`, `db_delete`, each `(connectionId, sql, reason, database?, maxAffectedRows = 100)`, sharing one pipeline. `reason` is required and shown to the approver. `maxAffectedRows` is 1–1000; a value outside the range is refused, not clamped.
- Result: `status` (`executed`, `refused`, `denied`, `expired`, `rolled_back`, `failed`, `unknown`), `affectedRows` when executed or rolled back, `approval` (`manual` or `auto`), and a human-readable `message`. `failed` means nothing was committed. `unknown` *(proposal)* means the commit may or may not have happened, for example a lost connection during `COMMIT`; the message says to verify the data and not to retry blindly, and the audit trail and dashboard show the same state. Client cancellation is ignored once `COMMIT` has started.
- Generated keys and returned rows are not part of the result *(proposal)*; the agent reads them back with `db_query`.
- All three are registered in `ToolCatalog` under the database group, so `tools_policy` can disable each one. MCP server instructions describe them, and state that an agent must not approve its own requests or call dashboard mutation routes.

**Connection permissions**

- Three stored flags per connection, one per operation, all off by default, including for imported and already registered connections.
- They replace `AllowAgentMutations` in the form, the REST DTOs and the `db_list_connections` view. A previously stored `AllowAgentMutations` value grants nothing *(proposal)*; it was never enforced.
- `RequireApprovalForMutations` is not consulted, and its checkbox is removed from the connection form *(proposal)*: a stored "no approval" flag would be a permanent auto-allow, which contradicts a temporary one. The stored field stays.

**Eligibility** (checked on request, and again immediately before execution)

- Providers: SQLite, MySQL, PostgreSQL. Redis and Elasticsearch are refused.
- Environment `ReadOnly` is refused, including during an auto-allow *(proposal)*.
- The connection's flag for the requested operation must be on.
- `Production` connections can be approved per request but cannot get an auto-allow *(proposal)*.

**Statement guard** *(proposal unless listed under "Decided by the user")*: a new strict check dedicated to the write tools, failing closed. It does not rely on `SqlSafety.Classify`, which only inspects the first keyword of a mutation.

Rules for all three:

- Exactly one statement; one trailing semicolon is tolerated.
- It starts with the tool's own form: `INSERT INTO <table>`, `UPDATE <table>` or `DELETE FROM <table>`. Modifiers between these words (`IGNORE`, `OR REPLACE`, `LOW_PRIORITY`, `QUICK`) are refused.
- Outside string literals and quoted identifiers, no other write or schema keyword appears anywhere (`insert`, `update`, `delete`, `merge`, `truncate`, `drop`, `alter`, `create`, `grant`, `revoke`, `attach`, `detach`, `vacuum`). `replace` is accepted only as a function call.
- `WITH` and `RETURNING` are refused anywhere. PostgreSQL can carry another write inside a `WITH` clause.
- No SQL comments of any kind (`--`, `/* */`, `#`). MySQL executes the contents of `/*! */`.
- Anything the tokenizer cannot read unambiguously under every supported provider's quoting rules is refused, for example a backslash inside a string literal, dollar-quoted strings, or unbalanced quotes or parentheses.
- Only one target table. Multi-table forms (`UPDATE a JOIN b`, `UPDATE a, b`, `UPDATE ... FROM`, `DELETE ... USING`, `DELETE a FROM a JOIN b`) are refused. Subqueries that only read are allowed.

Per operation:

- `update` and `delete`: a `WHERE` keyword exists outside parentheses, string literals and quoted identifiers.
- `insert`: `VALUES`, MySQL `SET` and `SELECT` sources are accepted. Every upsert or conflict clause is refused (`ON DUPLICATE KEY`, any `ON CONFLICT`).

**Target checks** (against the live schema, before approval is requested and again before execution; if a check cannot be completed, the request is refused)

- All providers: the target is a base table, not a view, because a view hides the tables the other checks must inspect *(proposal)*.
- MySQL: the table uses a transactional engine and has no trigger for the requested operation, because such writes might survive a rollback *(proposal)*.
- `delete`, all providers: no foreign key referencing the table has `ON DELETE CASCADE`, whether or not the targeted rows have children. `ON DELETE SET NULL` and `SET DEFAULT` are refused for the same reason: they change child rows the limit does not count *(proposal)*.
- SQLite `insert` and `update`: a table whose definition contains `ON CONFLICT REPLACE` is refused, because a plain statement on it can delete rows *(proposal)*.

**Provenance columns** *(proposal unless listed under "Decided by the user")*

- Columns, matched case-insensitively: `created_at`, `created_by`, `updated_at`, `updated_by`.
- The agent must assign every one that exists on the target table *(decided)*. One missing column refuses the request before approval, and the message names the columns; `db_get_schema` shows them. A column the table does not have is not required, and the tool result says it was not set *(decided)*.
- Eling writes the values, never the agent *(decided)*. `_at` is the server clock at execution; `_by` is `agentIdentity` from Settings, used verbatim, defaulting to the machine's git `user.email` + `.eling`. A literal the agent wrote for those columns is replaced, and the approval card shows the statement as it will run, so the approver sees the final values.
- `db_insert`: all four when present. `db_update`: `updated_at` and `updated_by` when present; assigning `created_at` or `created_by` is refused, because creation facts are not the update's to rewrite. `db_delete`: none, since the row is removed.
- Type checks, refused before approval: `_at` must be a date/time column (text is accepted on SQLite), `_by` must be a character column. If a type cannot be determined, the request is refused.
- Values are written in the column's own literal form for the provider. An identity the literal syntax cannot express safely, or one containing control characters, is refused.
- Everything happens in the same transaction, so a refused or rolled-back write leaves nothing stamped, including when an auto-allow skipped the approval.

**Row limit** *(proposal)*

- The statement runs inside an explicit transaction. If the affected count exceeds `maxAffectedRows`, the transaction is rolled back and the result is `rolled_back` with the count. This applies to all three operations.
- Rollback does not return consumed auto-increment or sequence values; the tool descriptions say so.

**Approval queue**

- One machine-shared file in the central Eling directory, written under a cross-process mutex with atomic replace, following the commit-lease store pattern. It holds pending requests and auto-allow grants.
- Request states: `pending` → `approved` → `executing` → `done`; or `pending` → `denied` / `expired`. All transitions happen under the mutex. Only the MCP process that created a request may move it to `executing`.
- The waiting process refreshes a heartbeat. A request with a stale heartbeat is expired and cannot be approved *(proposal)*.
- Wait limit: 50 seconds by default, adjustable in the dashboard up to 300 seconds. The setting is machine-wide, stored in the central Eling directory, read at the start of each call, with a minimum of 10 seconds *(location and minimum are proposals)*. The tool sends MCP progress notifications while waiting. Timeout or client cancellation expires the request. An approval that loses the race to expiry is rejected, and the dashboard says so.
- Finished requests are removed after 24 hours; the audit trail is the history *(proposal)*.
- Changes are pushed to the dashboard through the existing coordinator relay on a new `db-approvals` topic.

**Auto-allow**

- Scoped to one connection and a set of chosen operations: `insert`, `update` or both. It applies to write tools called from any agent or chat on this machine, and to every database of a server-level connection. An operation outside the set still asks for approval.
- One grant per connection, with one expiry. Saving a new one replaces it *(proposal)*.
- Only `insert` and `update` that the connection permits can be chosen. At least one is required.
- `delete` is never part of a grant. The `db_delete` path does not read grants at all, so a hand-edited or corrupt grant that names `delete` has no effect.
- Durations: 5, 15, 30 or 60 minutes, or a custom number of minutes up to 240 *(proposal)*.
- It can be started together with approving an `insert` or `update`, or on its own from the connection *(proposal)*. When approving, the requested operation is preselected *(proposal)*. A `delete` approval offers no auto-allow of any kind *(proposal)*. Starting a grant does not approve other already pending requests *(proposal)*.
- It can be revoked at any time. It survives a dashboard restart until its expiry time.
- It is removed when the connection is deleted, or when its connection string, environment or operation permissions change. Pending requests for that connection expire at the same moment.
- It skips only the approval click. Eligibility, the statement guard, the target checks, the row limit and auditing still apply.

**REST routes** *(shapes are proposals)*

- `GET /api/db-approvals` (pending requests and active grants)
- `POST /api/db-approvals/{requestId}/approve`, optional body `{ autoAllow: { minutes, operations } }`; refused for a `delete` request, which then stays pending
- `POST /api/db-approvals/{requestId}/deny`
- `PUT /api/db-approvals/grants/{connectionId}`, body `{ minutes, operations }`
- `DELETE /api/db-approvals/grants/{connectionId}`
- `GET` and `PUT /api/db-approvals/settings`, body `{ waitSeconds }` (10-300; out of range is refused)
- A refused grant (`ReadOnly`, `Production`, `delete` in the operations, an operation the connection does not permit, no operation, bad duration) returns an error and writes nothing.

**Dashboard** *(look is a proposal)*

- New `/dashboard/approvals` page with its own sidebar entry and a pending-count badge. It holds the pending queue, the active auto-allows (with a control to start one) and the wait limit. In this phase it lists database requests only.
- Per-connection operation permissions are edited in the connection form on Databases; enabling or disabling each tool stays on the Tools page; decision history is read in Audit Trail.

- Because a request has a deadline, the sidebar badge is visible from every dashboard page and leads to the Approvals page, and a new request raises a browser notification, so it is seen while the dashboard tab is in the background. Clicking it opens the Approvals page. Notifications carry the connection name, not the SQL *(proposal)*.
- Notification permission is requested from a user action. If it is denied or unsupported, the page says so and the in-page indicator still works. A dashboard tab must be open; nothing notifies when none is.
- The wait limit is edited on the Approvals page.
- The page shows, per request: the statement as it will run and the identity, then operation (with `delete` visually distinct), connection name, environment, database, reason, row limit and time left. Actions: Deny, Approve once, Approve with auto-allow, with `insert` and `update` checkboxes and a duration picker (hidden for `delete` requests and for `Production`).
- Every active auto-allow shows its operations, its countdown and a Revoke button.

**Audit**

- Each entry carries the operation. Recorded: refused, requested, approved, denied, expired, executed (with affected rows and `manual` or `auto`), rolled back, failed, unknown outcome, grant created, grant revoked or expired by the system.
- After a successful write, or an `unknown` outcome, the connection's read cache is invalidated.

**Tests**

- Statement guard: accepted forms per operation and provider, a refusal case for every rule above, and each tool refusing the other two verbs.
- Target checks on temp SQLite: view, cascading and set-null foreign keys, `ON CONFLICT REPLACE`.
- Provenance: insert missing one of the four names the column in the refusal; a table lacking a column still works and says so; update assigning `created_at` refused; agent-supplied `*_by` replaced; identity containing a quote escaped correctly; wrong column type refused; the rewritten statement shown on the card; values present after both an auto-allowed and a manually approved write.
- Permissions and grants: each flag gates only its own operation; a grant for one operation does not cover another; `db_delete` waits for approval while an `insert` and `update` grant is active, and even when the stored grant is edited to name `delete`; a grant or an approve-with-auto-allow that involves `delete` is refused; a stored legacy `AllowAgentMutations` grants nothing.
- Store: state transitions, approve/expire race, stale heartbeat, grant expiry with a controlled `TimeProvider`.
- Tools, on temp SQLite: each result status; no data change on every status except `executed`; eligibility re-checked after approval; revoked or expired grant requires approval again.
- Routes: approve, deny, grant create and revoke, grant refusals, wait-limit read and write with out-of-range refusal.
- Outputs and errors contain no credentials.

### 1.2 Out of scope (this phase)

- **Multi-statement transactions (`db_transaction`):** excluded by the user. A transaction left open across tool calls would hold locks while waiting. A single call carrying a statement list was discussed as a possible later design.
- **DDL, `TRUNCATE`, upsert and `REPLACE` through the agent:** they change schema or silently overwrite or delete rows.
- **Fixing the existing dashboard `/mutate` route:** reading the code shows two defects (stacked statements are accepted when the first keyword is a mutation; `MaxAffectedRows` only caps the reported count after the change has committed). The route also runs DDL, which cannot always be rolled back, and the UI always sends a 1,000-row limit, so enforcing it changes behavior that works today. It gets its own design; folding it in was rejected. Until then both defects remain. The write tools have their own guard and bounded execute and use neither.
- **Affected-row preview or before/after values on the approval card:** it needs a rewrite of an arbitrary statement into `SELECT`, which differs per provider. The card shows the SQL and the row limit instead.
- **Undo:** needs before-images. The user's own backups remain the recovery path.
- **Dashboard authentication:** needed to turn the gate into a security boundary (§5); it affects the whole dashboard and deserves its own spec.
- **The dashboard's built-in agent chat:** only the MCP surface gets the tools *(proposal)*.
- **Desktop app approval UI:** the dashboard is the approval surface.

## 2. Approaches considered

| Option | How it works | Trade-off |
|---|---|---|
| **A. Tool waits (picked)** | Shared file queue; the MCP process waits, then executes | A write can only run while the requester is waiting; bounded by client tool-call timeouts |
| B. Return pending | Dashboard executes on approval; a second tool reads status | No timeout problem, but the change can run long after the agent moved on, on data that changed |
| C. In-memory queue in the dashboard process | MCP process talks to the dashboard over HTTP | Most centralized, but queue and grants are lost on restart or owner handover |

The user picked A.

## 3. Architecture

```text
agent -> write tool (MCP process, possibly not the dashboard owner)
           eligibility + guard + target checks - fail -> refused
           grant covers op? - yes ----> execute in transaction
                |no
           write pending request -> relay "db-approvals" -> dashboard
           wait (heartbeat, progress)  <---- shared file ---- approve / deny
           re-check all -> execute in transaction -> audit
```

- `Eling.Core/Database`: statement guard, target checks, approval store and its models, transactional bounded execute on `IDatabaseAdapter` (affected count plus committed or rolled back) for the three SQL adapters.
- `Eling.Backend`: the three write tools, approval routes, relay notifier, DI in both the MCP host and the dashboard host.
- `Eling.Dashboard`: Approvals page, sidebar badge, notifications, identity setting, grant controls, connection form change.

**Left to the builder:** type and file names, polling interval, heartbeat and staleness values, component structure, and how the non-transactional engine check is queried.

## 4. Implementation phases

Precondition *(proposal)*: the working tree currently holds uncommitted database work (`DatabaseEndpoints.cs`, several Databases page files, a new SQL workspace folder). That work is not part of this feature. Implementation starts after it is committed, and never stages or rewrites it.

| # | Phase | Verification |
|---|---|---|
| 1 | Statement guard, target checks, connection permissions, bounded transactional execute | Core tests |
| 2 | Approval store and grants | Store tests including races and expiry |
| 3 | Write tools, catalog and instructions | Tool tests on temp SQLite |
| 4 | Routes and relay | Route tests |
| 5 | Dashboard UI | `tsc --noEmit`; manual end-to-end approve, deny, timeout, auto-allow, revoke |

MySQL and PostgreSQL behavior needs a manual run against a disposable local server. The agent does not run test mutations against shared databases.

## 5. Risks and open questions

- **Not a security boundary.** The dashboard API is only restricted to localhost. An agent with shell or HTTP access can technically call the approve or `/mutate` routes, or edit the shared file. The gate prevents accidents, not deliberate bypass. While the `/mutate` defects remain (§1.2), that route also has no working row limit or single-statement rule.
- **Client timeouts.** Cancellation or a dead process expires the request. A client that gives up silently, staying connected and sending no cancellation, cannot be detected: an approval given after that, within the wait limit, still runs the write, which breaks anti-goal (b). The short default makes this unlikely but does not rule it out. Raising the limit raises the risk, and the setting says so. Verify with the clients in use.
- **Side effects inside the database.** PostgreSQL and SQLite triggers, `ON UPDATE` cascades, and functions called by a statement can change other rows, and those are not counted by the row limit.
- **Hidden foreign keys.** The delete check sees only constraints the database account can see.
- **Rewriting risk.** The stamp is added by string surgery on the agent's statement. A form the guard accepts but the rewrite handles badly would change behaviour; keep the rewrite to replacing assignments, and test every accepted shape.
- **Agents must know the schema first.** A missing provenance column refuses the request, so an agent that skips `db_get_schema` pays a round trip per table. The tool descriptions say to read the schema first.
- **Stamping is not history.** Only the latest values are kept; the audit trail, not the row, holds who changed what and when.
- **`WHERE` is not narrowness.** `WHERE 1=1` passes the guard; the row limit is the actual bound.
- **Process death during execution.** A request can be left in `executing`. It must be shown as outcome unknown, never retried.
- **Strict guard false refusals.** Some legitimate statements will be refused, and tables that others cascade from cannot be deleted from at all. The message names the rule so the agent can rewrite the statement.
