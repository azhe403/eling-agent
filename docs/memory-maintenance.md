# Eling Memory Maintenance Architecture & Flow

This document describes how `memory_maintenance` keeps the memory store healthy: which operations exist, how detection and apply are split, and how the newer archive and export-to-skill paths let an agent shrink a store without losing information. It is the operational companion to `docs/recall-architecture.md` and `docs/semantic-judge-architecture.md`.

- **Status:** Live reference — describes the current on-disk behavior, not a draft.
- **Supersedes:** detection sections of `docs/superpowers/specs/2026-09-01-memory-maintenance-design.md` and `docs/superpowers/specs/2026-11-27-memory-maintenance-advisory-detection-design.md` where they conflict; those specs remain the historical record.
- **Source of truth:** `Eling.Core/Memory/MemoryMaintenanceService.cs`, `MaintenanceRequest.cs`, `MaintenanceOperation.cs`, `MaintenanceProposedAction.cs`, `MaintenanceStats.cs`.
- **Exposed as:** MCP tool `memory_maintenance`, REST `POST /api/memory/maintenance`, dashboard `/maintenance`.

---

## 1. Purpose

A memory store grows by every `memory_save` that survives its own dedup pass. Over time that produces three problems the pipeline addresses:

1. **Duplicates** — the same rule saved twice, once verbatim and once paraphrased.
2. **Stale noise** — session-scoped incident notes and "verified live" facts that are no longer true and no longer useful in recall.
3. **Index drift** — files on disk that the FTS index does not know about, and index entries whose file is gone.

The tool is **non-destructive by default** (dry-run) and **offline** (deterministic keyword similarity, no embeddings). It never deletes on the strength of a similarity score alone; destructive or irreversible moves are gated.

---

## 2. Scope resolution

`scope` resolves like `memory_list`/`memory_search`: `project` | `project-local` | `global` | `merged` (default `merged`).

- `merged` runs the pipeline **per tier** — project-local, then project, then global. Each tier gets its own storage list, so a finding's `scope` label is always truthful and dedup/merge never cross tiers.
- An unwired local shard or an uninitialized project scope contributes an **empty** scan, never a crash and never another scope's list.
- `project` that has not been initialized is skipped, mirroring `IScopedMemoryService.ListAsync("project")`.

---

## 3. Pipeline: detect, then apply

Every run is two phases. **Detect** produces findings with zero mutations. **Apply** runs only when `dryRun` is `false`, and only on the findings that are allowed to apply.

```
        RunAsync(request)
              │
   ┌───────────┴───────────┐
   │ for each scope in      │   project-local, project, global
   │ request.Scope          │   (merged → all three, each its own list)
   ├─────────────────────────┤
   │  DETECT                 │
   │  dedup → merge →        │
   │  cleanup → reconcile →  │
   │  archive → exportSkill  │
   │  (zero mutations)       │
   ├─────────────────────────┤
   │  dryRun?                │
   │   YES → return findings │
   │   NO  → APPLY approved  │
   │         findings        │
   └─────────────────────────┘
```

### 3.1 Operations

The operations are requested via `operations` (an array); each has a detection path and, where it mutates, an apply path.

| Operation | Detect | Proposed action | Apply gate | What it does |
|---|---|---|---|---|
| `dedup` | exact-normalized content groups (same `type`, `Trim().ToLowerInvariant()`) | `merge` | **auto-apply** | Survive the oldest ULID; absorb the rest as `Superseded` |
| `merge` | fuzzy Jaccard groups among `Active`, same-type, not already dedup'd | `merge` | **advisory** (needs `approveFindingIds`) | Same survivor/absorb semantics as dedup, but the score only says "likely the same" — a human/agent decides |
| `cleanup` | empty content; `Archived`/`Superseded` older than `staleDays` | `delete` | **advisory** | Permanently delete |
| `reconcile` | index-vs-disk drift | `index` / `removeFromIndex` | **auto-apply** | Currently a no-op (not yet implemented) — reported as `noop`, never faked |
| `archive` | ids the caller named in `archiveMemoryIds` | `archive` | **auto-apply** (naming the id IS the approval) | Status → `Archived`, content kept, leaves recall |
| `exportSkill` | ids the caller named in `exportSkillMemoryIds` | `archive` | **auto-apply** | Status → `Archived` **and** the finding instructs the agent to create the skill (agent-side) |

| `consolidate` | ids in `consolidateMemoryIds` (>= 2 in one scope) plus non-blank `consolidateContent` | `merge` | **auto-apply** (ids + content IS the approval) | Agent-authored merge: oldest id survives and takes the agent's text, tags are unioned, the rest become `Superseded` |

Defaults when `operations` is omitted: `dedup, merge, cleanup`. `archive` and `exportSkill` are opt-in because they need an explicit id list; `reconcile` is opt-in while it has no store resolver.

### 3.2 Auto-apply vs advisory

`ApplyApprovedAsync` decides, per finding:

- **Auto-apply** — runs when `dryRun` is false, no approval needed: `dedup`, `reconcile`, `archive`, `exportSkill`.
- **Advisory** — runs only when the finding `key` is in `approveFindingIds`: `merge` (fuzzy) and `cleanup`.

This split is the core safety rule: **exact-duplicate and explicit-id operations are reversible or harmless, so they apply on their own; anything that destroys or overwrites based on a guessed similarity score requires an explicit approval round-trip.** Typical agent flow: `dryRun: true` → inspect findings → `dryRun: false` with the `approveFindingIds` of the merge/delete items to execute.

### 3.3 Reconcile today

`DetectReconcileCandidates` returns an empty list - index reconcile is not implemented, and apply reports any reconcile finding as `noop: index reconcile not yet implemented` instead of pretending it ran. `orphanFiles`/`danglingEntries` are therefore structurally zero until a store resolver lands. Because of that, `reconcile` is not a default operation, and when it is requested explicitly the report carries a note `reconcile skipped: no store resolver for scope <scope>` so zero findings cannot be read as zero drift.

---

## 4. Merge semantics (dedup + fuzzy)

Identical for both:

- **Survivor:** the memory with the smallest `MemoryId` (ULID sorts by creation time → **oldest wins**). Its content is kept unchanged; the value of the merge is tag/source consolidation.
- **Tags:** union of all group members (distinct, case-insensitive).
- **Source:** most recent non-empty `source` among members.
- **Survivor type:** kept, unless the survivor is a fact or note and a preference, decision or lesson is merged into it: it then takes the type of the most recently updated of those, so a rule stays in the standing baseline.
- **Survivor status:** stays `Active`.
- **Absorbed memories:** status → `Superseded`, `updatedAt` = now. Files remain on disk (non-destructive; excluded from recall).

### 4.1 Why the oldest-wins rule is the hazard

Because the survivor is the **oldest** member, a "revision chain" — where a later memory corrects or extends an earlier one — is the case Jaccard most often **should not** merge. The store's own test of this: a dry run at threshold `0.3` on a ~780-memory corpus produced 18 fuzzy groups; reading all 39 memories showed only 2 were true duplicates and the other 16 were revision chains or complementary facts. Merging a revision chain keeps the stale version and buries the correct one.

**Rule of thumb:** run `merge` as advisory, read each group's contents, and approve only the genuine duplicates. For revision chains, prefer hand archiving the stale member (or `cleanup`) over merging.

### 4.2 Consolidate: merge with the agent's text

`merge` keeps the oldest content verbatim, which loses detail from the absorbed members. `consolidate` is the agent-side fix, same split as `exportSkill`:

1. **Find** overlap with `merge` (advisory dry run) or `recall`/`memory_search`.
2. **Read** the group's contents; decide they really overlap and write one merged text that keeps every still-valid detail.
3. **Apply** with `operations: ["consolidate"]`, `consolidateMemoryIds: [...]`, `consolidateContent: "<merged text>"`.

The server only does the bookkeeping: oldest id survives and receives the text, tags are unioned, the rest become `Superseded`. It never writes merged prose itself, so blank content or fewer than two ids in a scope yields no finding and counts `Skipped`. This is the safe path for revision chains: the agent can keep the newer, correct wording instead of the oldest.

---

## 5. Archive: shrink without delete

`archive` is the non-destructive way to pull session-scoped memories out of recall. `Archived` memories stay in the store, and the MCP tool `memory_set_status` with `status: "active"` brings one back. The same tool archives or supersedes memories directly, without a maintenance run, and never touches their content. `memory_delete` is the only permanent exit.

- **Trigger:** the caller passes `archiveMemoryIds`. Naming an id is the approval — no `approveFindingIds` round-trip.
- **Detect:** an id that exists in a scanned scope becomes a finding; an id that exists in no scanned scope is counted `Skipped` (a caller mistake worth reporting, not a silent no-op).
- **Apply (auto):** status → `Archived`, content and tags untouched.
- **Effect on recall:** `RecallService` filters both topic hits and overflow to `MemoryStatus.Active`, so archived and superseded memories never appear in `recallMemories` or `recallSummary`.

---

## 6. Export to skill: agent-side, server instructs

`exportSkill` turns a set of durable memories into a reusable skill and archives the source memories so they leave recall. The caller names the source memories in `exportSkillMemoryIds`; the server groups **all of them into a single finding** (one skill from many memories) and archives each. The split between server and agent is deliberate:

- **Server** (deterministic, cheap): marks every source memory `Archived` and returns one instruction in the finding's `result`:
  - one memory: `archived; create skill '<suggested-name>' with body from the memory content (description: ...); agent may rewrite or merge with existing skills`
  - several: `archived N memories; create one skill '<suggested-name>' by consolidating their content (description: ...); agent may rewrite or merge with existing skills`
- **Agent** (judgment): reads the instruction, gathers each source memory's content (they stay on disk, just out of recall), checks the existing skill catalog, then either creates one new skill (`skill_save`) that consolidates the sources, rewrites an existing skill, or merges into a related one. The agent owns naming, description, and the consolidation itself.

The server never writes the skill. This keeps the creative/merging decision in the agent's hands (it can search, compare, and avoid duplication) while the server guarantees the source memories do not linger in recall.

- **Stats:** `exportedToSkill` counts **skills** (findings), `archived` counts **memories**. Exporting N memories into one skill is `exportedToSkill = 1`, `archived = N`.
- **Suggested name:** first 5 words of the first source memory's content, kebab-cased, max 50 chars — a placeholder the agent is expected to improve.
- **Suggested description:** that content truncated to 120 chars, unless the caller supplied `exportSkillName` / `exportSkillDescription`.
- **Trigger:** the caller passes `exportSkillMemoryIds` (naming the ids is the approval). Ids in no scanned scope count `Skipped`.

### 6.1 Typical agent workflow

1. **Gather** — the agent already knows which memories are candidates (from `recall`, `memory_search`, or this maintenance run's findings). It passes those ids together with a skill name and description.
2. **Export** — `memory_maintenance` with `operations: ["exportSkill"]`, `exportSkillMemoryIds: [id1, id2, ...]`, `exportSkillName`, `exportSkillDescription`. The server archives every id and returns one finding.
3. **Author** — the agent reads the instruction, pulls each source memory's content (`memory_get` still serves archived memories), consolidates them into one coherent procedure, and calls `skill_save`. It may instead rewrite or merge into an existing skill when that fits better.
4. **Result** — the memories are out of recall, the skill is in the catalog, and the knowledge is reusable across projects.

---

## 7. Similarity (`MemorySimilarity`, pure static)

- `Normalize(string)`: trim, lowercase, split on whitespace/punctuation → token set.
- `CalculateJaccard(a, b)`: `|A ∩ B| / |A ∪ B|` over normalized token sets. Used by the fuzzy `merge` detector.
- Exact-normalized dedup is the string-compare path, not Jaccard.
- A blended Dice+containment metric also exists (used by smart-save at `0.60`); maintenance deliberately sticks with Jaccard and exposes `similarityThreshold` on the wire so the caller tunes precision.

Deterministic and offline; unit-testable without any service.

---

## 8. Component map

| Component | Location | Responsibility |
|---|---|---|
| `IMemoryMaintenanceService` | `Eling.Core/Memory/IMemoryMaintenanceService.cs` | Interface + `MaintenanceRequest`/`Report`/`Finding`/`Stats` |
| `MemoryMaintenanceService` | `Eling.Core/Memory/MemoryMaintenanceService.cs` | Pipeline orchestration (detect/apply, per scope) |
| `MemorySimilarity` | `Eling.Core/Memory/MemorySimilarity.cs` | Normalization + Jaccard (pure static) |
| `MaintenanceOperation` / `MaintenanceProposedAction` / `MaintenanceScope` | `Eling.Core/Memory/*.cs` | Enums: operations, proposed actions, scopes |
| `MemoryMaintenanceTool` | `Eling.Backend/Mcp/Tools/MemoryMaintenanceTool.cs` | MCP tool `memory_maintenance` (thin mapper) |
| `MemoryMaintenanceEndpoints` | `Eling.Backend/Endpoints/MemoryMaintenanceEndpoints.cs` | `POST /api/memory/maintenance` |
| Recall filter | `Eling.Core/Recall/RecallService.cs` | Excludes `Archived`/`Superseded` from topic hits and overflow |

Service keeps all pipeline logic in Core; the MCP tool and endpoint stay thin mappers.

---

## 9. Stats and error handling

- **Per-finding failures** do not abort the pipeline: each finding is wrapped in try/catch, recorded as `result = "failed: <type>: <msg>"` and counted in `stats.Failed`; the run continues.
- **`stats`** reports `memoriesScanned`, per-detection counts (`duplicateGroups`, `mergeGroups`, `cleanupCandidates`, `archiveCandidates`, `orphanFiles`, `danglingEntries`), and applied counts (`merged`, `superseded`, `deleted`, `archived`, `exportedToSkill`), plus `skipped` and `failed`.
- **Concurrency:** a save mid-run may invalidate a finding; actions are idempotent and conflicts are skipped with `skipped`, never aborted. Re-running the report confirms the end state.
- **Validation:** `similarityThreshold` outside `[0,1]` or `staleDays < 0` throws `ArgumentOutOfRangeException`.

---

## 10. Testing

- `tests/Eling.Core.Tests/MemoryMaintenanceServiceTests.cs`: dedup group detection; merge semantics (oldest ULID survives, tag union, newest source, absorbed → `Superseded`); only `Active` dedup'd; fuzzy pairs same-type only; transitive-closure grouping; threshold boundary; cleanup detection; **dry-run mutates nothing**; fuzzy merge and delete apply only when approved; archive (apply, dry-run, unknown-id → skipped); export-to-skill (single id, **multiple ids → one finding with all ids archived**, instruction names the consolidated skill, dry-run groups ids without mutating, unknown-id → skipped); per-action failure continues the pipeline.
- `tests/Eling.Core.Tests/RecallServiceChainTests.cs`: topic hits and overflow exclude `Archived` and `Superseded`.
- Run `dotnet test` per csproj with an isolated `--artifacts-path`, never solution-wide, and never concurrently with the dashboard vitest suite on this machine.
