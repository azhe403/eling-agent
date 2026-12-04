# Memory Maintenance — Advisory Detection with Optional Judge

- **Date:** 2026-11-27
- **Status:** Draft — pending user approval
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `Eling.Backend.Tests`, `Eling.Core.Tests`, `eling-dashboard`
- **Extends:** `docs/superpowers/specs/2026-09-01-memory-maintenance-design.md` — supersedes its detection behaviour; that spec remains the source of truth for scope resolution, apply gating, and merge semantics. Output contract superseded by `2026-11-27-memory-digest-design.md`: findings feed the digest instead of being the primary artifact. Detection and no-auto-merge rules below still stand. Plan to be written via `writing-plans` after approval.

## 1. Intent & why

`memory_maintenance` reports zero findings on a 736-memory corpus with its default settings. That is a false negative, not a clean store. A dry run of the identical pipeline with `similarityThreshold` lowered from `0.8` to `0.3` returns **19 merge groups** (9 project-local, 10 global). Examples inspected by hand:

- Two facts about workspace-catalogue scratch pruning where the second extends the first with peer-process and path-boundary details.
- Two facts about `TaskCanceledException` in `SqliteAuditIndex.OpenConnectionAsync` — one from startup rebuild, one from a 500 endpoint — describing one root cause.
- Two active preferences giving opposite language instructions ("all communication in English" vs "chat in Bahasa Indonesia, bang").

Root causes, verified in source:

1. `DetectExactDuplicates` (`MemoryMaintenanceService.cs:144-167`) groups only exact `Trim().ToLowerInvariant()` content of the same `MemoryType`; no paraphrase is ever a duplicate.
2. `DetectFuzzyMergeGroups` (`:169-244`) uses `MemorySimilarity.CalculateJaccard`, a set-overlap/union ratio that penalises length differences, at a default threshold of `0.8`. `MemorySimilarity.CalculateSimilarity` (`:92`) — the blended 60% Dice + 40% max-containment metric — already exists, is used by smart-save at threshold `0.60`, and scores extended versions ≥ 0.9 in `MemorySimilarityTests`. Maintenance never uses it.
3. `DetectReconcileCandidates` (`:288-294`) is a hard-coded empty list, so `orphanFiles` and `danglingEntries` are structurally always zero.
4. `DetectCleanupCandidates` (`:246-286`) only catches empty content and stale `Archived`/`Superseded` memories. Stale `Active` rules and contradictions have no category; the seven stale `.eling/docs/` memories in this workspace had to be deleted manually.

The change must make the report trustworthy without deleting anything on the strength of token overlap alone.

## 2. Goals

1. A default run surfaces genuine overlap candidates on the current corpus.
2. Fuzzy and contradiction findings are **advisory**: nothing is merged, superseded, or deleted because of them.
3. Exact-normalised duplicates keep their existing auto-apply behaviour.
4. Reconcile actually compares files against the index and reports drift.
5. An **optional** judge pass classifies shortlisted groups with the existing `ISemanticJudge`, degrading safely when the provider is unavailable or unconfigured.
6. Stale-Active and contradiction candidates are available as opt-in advisory operations.

## 3. Non-goals / anti-goals

- No auto-merge for fuzzy matches; no auto-delete for review findings.
- No new embeddings, new provider, or changes to save-time smart-save behaviour.
- No cross-scope dedup/merge; scope isolation stays as designed.
- No agent-driven sweep that replaces deterministic candidate generation.
- No dashboard redesign or new page — at most a label/gating update to an existing maintenance view.
- No change to `memory_save`/recall contracts.

## 4. Constraints

- All repo artifacts in English. No commit without explicit user approval.
- Per-project test rule: run only changed-file / LITE tests via `--artifacts-path`, never solution-wide, and never concurrently with the dashboard vitest suite on this machine.
- Deterministic and offline by default; the judge is opt-in and must fail soft.
- Markdown memory files are the source of truth; the index is rebuildable.
- `IMemoryIndex` has no API to enumerate indexed IDs today, so reconcile needs a new contract.
- `dryRun: true` must remain mutation-free; per-finding failures must not abort the pipeline.

## 5. Approaches considered

| | Approach | Trade-off | Verdict |
|---|---|---|---|
| A | Better metric, keep fuzzy auto-merge | Small diff, but merging two complementary facts keeps the survivor's content verbatim and silently drops the absorbed detail | Rejected |
| B | Better metric, fuzzy findings advisory-only | Needs one new `proposedAction` and tool/dashboard gating; no silent information loss | **Chosen** |
| C | Keep Jaccard, lower default to 0.4 | Smallest diff, retains length-penalty flaw and the same merge hazard | Rejected |
| D | Judge-first agent sweep | Strongest semantics, but ~273k pairs for 740 memories, external cost/latency, and a new tool contract | Rejected as a replacement |
| E | Deterministic shortlist + optional judge pass | Reuses existing `ISemanticJudge` and the "heuristic retrieves, judge decides" pattern already used at save time; needs judge-failure handling | **Chosen** |

## 6. Design

### 6.1 Candidate generation

`DetectFuzzyMergeGroups` replaces `CalculateJaccard` with `MemorySimilarity.CalculateSimilarity`. Default `MaintenanceRequest.SimilarityThreshold` becomes `0.60`, matching `SmartSaveOptions.DuplicateThreshold`. The `similarityThreshold` wire parameter stays; its description changes from "Jaccard threshold" to "blended similarity threshold". The same-type filter and transitive-closure grouping stay. Exact dedup is unchanged and runs first. For a transitive-closure group, `Score` and `Reason` report the **strongest linking edge** (max pairwise score), e.g. `blended similarity 0.82 (group of 3)`; the weakest edge is not reported.

### 6.2 Advisory finding model

Add `MaintenanceProposedAction.Review`. Fuzzy findings use it instead of `Merge`; contradiction and stale findings use it too. `ApplyApprovedAsync` never applies `Review`: even when a finding key appears in `approveFindingIds`, it sets `Result = "advisory: manual consolidation required"` and leaves all memories untouched. Exact dedup findings remain `Merge` and auto-apply. The `merge` operation name stays on the wire for compatibility; its description becomes "find near-duplicates (advisory)". `MaintenanceStats` gains `ReviewGroups`.

`MaintenanceFinding` gains two optional fields: `double Score` (heuristic) and `string? JudgeRelation` (enum name from `SemanticRelation`). Both are informational only.

### 6.3 Judge phase (opt-in)

Add `MaintenanceOperation.Judge`. It is **not** in the default operations set. When requested:

- For each `Review` group produced by the fuzzy detector, take the oldest memory as `incoming` and the remaining members as `candidates`, then call `ISemanticJudge.JudgeAsync` once per group. Only shortlisted groups are judged.
- Map `SemanticRelation`: `Identical` → reason `judge: identical`; `Revision`/`Superset`/`Subset` → `judge: <relation> (merge manually to keep added detail)`; `Contradiction` → `judge: contradiction — resolve manually`; `Unrelated` → keep the finding but mark `judge: unrelated (heuristic false positive)`.
- `MemoryMaintenanceService` takes an optional `ISemanticJudge?` constructor parameter so existing test fixtures and hosts without a judge stay constructible. The backend DI graph, which already registers `ProviderSemanticJudge`, passes it in.
- Judge failure, timeout, or unconfigured provider: keep the heuristic finding, append `judge unavailable: <exception type>`, increment `MaintenanceStats.JudgeFailures`, and continue. Never surface the raw provider message into a finding reason; model-authored text is truncated to 400 characters as existing code does.

### 6.4 Reconcile

Add `Task<IReadOnlyCollection<MemoryId>> ListIndexedIdsAsync()` to `IMemoryIndex`, implemented in both `SqliteMemoryIndex` and `InMemoryMemoryIndex`. `DetectReconcileCandidates` takes the scope's storage and index, then produces:

- file ID absent from index → `MaintenanceProposedAction.Index`, auto-applied via `index.IndexAsync(memory)`;
- index ID absent from files → `RemoveFromIndex`, auto-applied via `index.RemoveAsync(id)`.

Apply methods replace the current `noop` branches. This mirrors `ISkillCatalogScanner`: disk is the source of truth, one bad entry never aborts the scan, and re-running is idempotent.

`MemoryMaintenanceService` today holds only `IScopedMemoryService`, which hides both storage and index; DI also has several indices (unkeyed head project, one per chain level, keyed `global`, keyed `project-local`). Reconcile therefore receives an optional Core-level `IMemoryStoreResolver` returning `(IMemoryStorage, IMemoryIndex)` for a `MaintenanceScope`. The Backend implementation resolves exactly the same tiers maintenance already scans — head project, `global`, `project-local` — and never an ancestor level. When no resolver is registered, reconcile produces no findings and adds a report note (§6.7); it must not silently report zero drift.

### 6.5 Stale and contradiction operations (opt-in)

Add `MaintenanceOperation.Stale` and `MaintenanceOperation.Contradiction`, both excluded from defaults.

- `Stale`: `Active` memories with `UpdatedAt` older than `StaleDays` → `Review` finding, reason `active for >Nd`. No deletion, ever.
- `Contradiction`: a **pairwise detector**, not a post-filter over merge groups. It shortlists all same-type pairs with blended similarity ≥ threshold, then judges each pair — capped at 50 pairs per run — and only `SemanticRelation.Contradiction` verdicts produce `Review` findings. This catches conflicts between non-oldest members of a 3+ group, which a one-judgement-per-group pass would miss. A judge is mandatory: requesting `contradiction` auto-enables the `judge` phase in the tool/endpoint request. If no judge implementation is registered, no contradiction findings are produced and §6.7 records why.

### 6.6 Tool, API, and stats contract

`MemoryMaintenanceTool` operation description becomes `dedup | merge (advisory) | cleanup | reconcile | judge | stale | contradiction`; defaults remain `dedup, merge, cleanup, reconcile`. Its documentation states that `approveFindingIds` cannot apply `Review` findings. `MaintenanceStats` gains `ReviewGroups` and `JudgeFailures`. The REST DTOs are updated for the new enum values and stats.

The tool's unconditional `_scoped.RebuildIndexAsync(scope)` after apply mode is **removed**: with targeted `IndexAsync`/`RemoveAsync` from reconcile plus each service's own index writes, a full rebuild would make reconcile untestable and silently hide the drift it was meant to report. An explicit rebuild-on-demand operation is out of scope.

### 6.7 Report notes

Add optional `IReadOnlyList<string>? Notes` to `MaintenanceReport`, serialized only when non-empty. It carries run-level conditions with no finding to attach to: `judge not registered; contradiction skipped`, `reconcile skipped: no store resolver for scope <scope>`, `judge-failed: <exception type>`. No synthetic findings and no log-only diagnostics — the MCP JSON and REST response carry the note so the caller can tell "zero findings" from "capability unavailable". Existing consumers see an absent field.

## 7. Verification

TDD, one failing test at a time, in `Eling.Core.Tests` and `Eling.Backend.Tests`:

- extended-version pair is grouped at threshold `0.60` using `CalculateSimilarity` (fails under the old Jaccard path);
- a `Review` finding stays unapplied and leaves statuses unchanged even when its key is approved;
- exact dedup still applies and supersedes the absorbed memory;
- dry-run mutates nothing, including the new reconcile paths;
- reconcile detects a storage-only ID and an index-only ID and fixes both in apply mode, and adds a report note instead of zero findings when no store resolver is registered;
- transitive group `Score` is the max edge, asserted exactly;
- contradiction auto-enables the judge phase and catches a conflict between the two non-oldest members of a three-member group; without a judge it adds a note and no findings;
- tool no longer calls `RebuildIndexAsync` after apply mode;
- judge verdict maps to the expected `JudgeRelation` and reason;
- judge throwing/unconfigured keeps the heuristic finding, increments `JudgeFailures`, and does not abort;
- stale and contradiction operations produce advisory-only findings;
- tool maps the new operations, stats, and review gating.

Live verification after implementation: default dry run on this workspace must report more than zero `ReviewGroups`, and no memory status may change.

## 8. Risks

- Blended similarity at 0.60 can group merely related memories; the advisory-only policy is the mitigation.
- Judge calls cost latency and can fail; shortlisting plus fail-soft keeps the default run unaffected.
- Adding a method to `IMemoryIndex` touches both production and in-memory fakes; all implementers must be updated.
- Pairwise scoring is O(n²) — about 273k comparisons at 740 memories — acceptable offline but worth measuring before enabling Judge by default.
- Transitive closure can build large groups; judge one group per call limits cost but may dilute meaning. Cap group size in the plan if tests show distortion.

## 9. What's left to the builder

Write the implementation plan from this document with `writing-plans`, then implement test-first. No code, no commit, and no tool-contract change happens until this document is approved.
