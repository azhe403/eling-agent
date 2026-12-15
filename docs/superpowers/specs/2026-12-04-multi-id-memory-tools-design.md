# Multi-Id memory_get / memory_delete — Design

Date: 2026-12-04
Status: Approved in conversation (2026-12-04)
Scope: Eling.Backend MCP tools (MemoryReadTool, MemoryWriteTool), their tests

## Intent & why

`memory_get` and `memory_delete` take one id per call. Cleaning up or reading a
batch of memories costs one tool call per id, and the user's standing rule is to
call tools one at a time — so a batch of ten ids is ten sequential calls, each
with its own coordinator notify and index rebuild for delete.

Decision (user, 2026-12-04): evolve the existing tools, do not add
`memory_get_many` / `memory_delete_many`.

## Goals

- `memory_get` and `memory_delete` accept an optional `ids` array in addition to
  the existing `id`.
- Exactly one of `id` / `ids` is provided per call.
- `id` calls keep the exact return shape of today (non-breaking).
- `ids` calls return a per-id result list; one bad id never hides the rest.
- Delete batch: one coordinator notify + one index rebuild, only when at least
  one id actually deleted.

## Non-goals

- No per-id scope (scope and project are per-batch, not per-id).
- No new tool, no ToolCatalog/dashboard change.
- No limit on how many ids an agent passes across calls; only the per-call cap.
- `memory_list`, `memory_search` unchanged.

## Approach

1. New separate tools (`memory_get_many` etc.) — rejected: duplicates the
   ToolCatalog + ToolsPolicyToggle + ToolsPolicy tests + toggle wiring, and
   agent skills already know the base names.
2. Evolve existing tools with an additive `ids` parameter — chosen. Backward
   compatible (id keeps its shape and semantics), one place for scope/project
   guard logic, matches the repo precedent: additive wire params only, no
   renames or removals (commit_lease intent rename was explicitly refused).

## Design

### Validation

- Both `id` and `ids` present → error: "Provide 'id' or 'ids', not both."
- Neither present → error: "Provide 'id' or 'ids'."
- Empty / whitespace-only string in `ids` → per-item error entry, not a
  whole-call failure (the id list stays a list of id-or-error).
- `ids` cap: 50 per call; over cap → error naming the cap.

### Return shapes

A single C# method has one return type, and the MCP SDK picks the wire shape
from the method's C# signature. Both tools therefore return an envelope record
with two fields: `id` calls populate `Single`; `ids` calls populate `Batch`.
The `id` path's `Single` payload is byte-identical to today's return.

`memory_get` returns `MemoryGetResult`:

```csharp
record MemoryGetResult(
    ScopedMemoryDto? Single,
    MemoryBatchGetResponse? Batch);

record MemoryBatchGetResponse(
    IReadOnlyList<MemoryGetItem> Results,
    IReadOnlyCollection<string> NotFound,
    IReadOnlyCollection<string> Errors);

record MemoryGetItem(
    string Id,
    bool Found,
    ScopedMemoryDto? Memory,
    string? Error);
```

`memory_delete` returns `MemoryDeleteResult`:

```csharp
record MemoryDeleteResult(
    bool Single,
    MemoryBatchDeleteResponse? Batch);

record MemoryBatchDeleteResponse(
    IReadOnlyList<MemoryDeleteItem> Results,
    IReadOnlyCollection<string> Deleted,
    IReadOnlyCollection<string> NotDeleted,
    bool IndexRebuilt);

record MemoryDeleteItem(
    string Id,
    bool Deleted,
    string? Error);
```

Duplicate ids in one batch: evaluated once per unique id, results emitted in
input order. Coordinator notify + index rebuild run once per batch, only when
at least one id actually deleted.

### Scope semantics

`scope` and `project` apply to the whole batch. The existing scoped/merged/
global resolution in each tool is extracted to a single-id helper; the batch
path loops over ids calling the same helper. Ancestor-targeting guard
(`ResolveAncestorProjectRoot`) still runs once per batch, not per id.

### Cross-tier delete (decided 2026-12-04)

Delete never needs a new parameter to reach another tier: the id is the
decision. For both `id` and `ids`, delete resolution is:

1. Try the tier named by `scope` (default `project`, as today).
2. If not found, try the remaining tiers in order project-local -> project
   -> global, and delete the first match.
3. The batch result reports the actual tier each id was deleted from
   (`MemoryDeleteItem.Scope`).

This is additive: calls that succeed today hit the same tier first. Calls
that returned false today may now find a copy in another tier. When the same
ULID exists as copies in several tiers, only the nearest match is deleted;
no silent mass deletion. `scope` is not used for lookup on the `ids` path
beyond this priority rule, and the tool description says so.

### Touchpoints

- `src/backend/Eling.Backend/Mcp/Tools/MemoryReadTool.cs` — GetByIdAsync
  signature + batch path + helper extraction.
- `src/backend/Eling.Backend/Mcp/Tools/MemoryWriteTool.cs` — DeleteAsync
  signature + batch path + helper extraction.
- `src/backend/Eling.Backend/Dtos/` — two new response DTOs.
- `tests/Eling.Backend.Tests/` — mixed-batch tests (some found, some not,
  one malformed), duplicate ids, `id`+`ids` conflict, cap, delete batch
  notify/rebuild-once.
- Convention checks before commit: ToolCatalogTests parity still passes
  (no new tool names), `CodeOrganizationConventionTests`,
  `CliWrapConventionTests`.

## Verification

`dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --filter
FullyQualifiedName~MemoryReadTool` and
`~MemoryWriteTool`, plus the convention tests, all green before commit.
