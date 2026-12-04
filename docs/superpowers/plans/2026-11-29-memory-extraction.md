# Memory Extraction Implementation Plan

> For agentic workers: use `subagent-driven-development` or `executing-plans`. Steps use `- [ ]` checkboxes.
>
> Spec: `docs/superpowers/specs/2026-11-29-memory-extraction-design.md`
>
> Goal: add conversation → candidate → approval memory management to the in-app agent chat.

## Global Constraints

- All artifacts English; chat Indonesian. No commit without explicit user approval.
- Per-csproj tests with isolated `--artifacts-path`; never full solution tests while frontend dev runs.
- Never put extraction on the critical path of `AgentTurnService`; failures are fail-open.
- Candidates are never Active memories and never enter recall/FTS before approval.
- Confirm destructive UI actions with the shadcn `AlertDialog`, never `window.confirm`.

## Task 1 — Prompt helper + parser (Core)

Files: create `src/backend/Eling.Core/Memory/ExtractionPrompt.cs`; test `tests/Eling.Core.Tests/ExtractionPromptTests.cs`.

Interfaces: `Build(IReadOnlyList<AgentMessageLike> messages)` → string; `Parse(string? raw)` → `IReadOnlyList<MemoryCandidateInput>`.

- [ ] **Step 1:** Write failing tests: valid JSON array, malformed returns empty, chatter-only returns empty, missing type falls back to `Fact`, content over 500 chars rejected.
- [ ] **Step 2:** Run filter → FAIL.
- [ ] **Step 3:** Implement pure prompt/parser; mirror `JudgePrompt` style, no provider calls.
- [ ] **Step 4:** Run filter → PASS.

## Task 2 — Candidate store (Core)

Files: create `IMemoryCandidateStore.cs`, `JsonMemoryCandidateStore.cs`, `MemoryCandidate.cs`; test `tests/Eling.Core.Tests/MemoryCandidateStoreTests.cs`.

- [ ] **Step 1:** Failing tests: save→list, status transitions, idempotent approve/reject, malformed JSON file tolerated.
- [ ] **Step 2:** Run filter → FAIL.
- [ ] **Step 3:** Implement JSONL store under `{dataRoot}/memory-candidates.jsonl` with a file lock.
- [ ] **Step 4:** Run filter → PASS.

## Task 3 — Extraction service (Core)

Files: create `IMemoryExtractionService.cs`, `MemoryExtractionService.cs`; test `tests/Eling.Core.Tests/MemoryExtractionServiceTests.cs`.

- [ ] **Step 1:** Failing tests: extract valid candidates; provider throws → empty; near-duplicate existing memory filtered; cap respected; evidence snippet trimmed.
- [ ] **Step 2:** Run filter → FAIL.
- [ ] **Step 3:** Implement service injecting a provider seam and `IMemoryService`/similarity helper.
- [ ] **Step 4:** Run filter → PASS.

## Task 4 — API + approval

Files: create `MemoryCandidateEndpoints.cs`, DTOs; test `tests/Eling.Backend.Tests/MemoryCandidateEndpointTests.cs`.

- [ ] **Step 1:** Failing tests: list pending; approve creates memory in requested scope and flips status; reject creates nothing; edit-before-approve persists changes.
- [ ] **Step 2:** Run filter → FAIL.
- [ ] **Step 3:** Implement endpoints wired to `IScopedMemoryService.SaveAsync` and candidate store.
- [ ] **Step 4:** Run filter → PASS.

## Task 5 — Agent turn hook

Files: modify `src/backend/Eling.Backend/Agent/Services/AgentTurnService.cs`; test `tests/Eling.Backend.Tests/AgentTurnExtractionTests.cs`.

- [ ] **Step 1:** Failing test: extraction throws → `TurnResponse` unchanged and no exception escapes.
- [ ] **Step 2:** Run filter → FAIL.
- [ ] **Step 3:** Inject optional extraction service; after final response append, call with bounded timeout inside try/catch; emit no SSE event.
- [ ] **Step 4:** Run filter → PASS.

## Task 6 — Dashboard suggested memories

Files: create `src/frontend/Eling.Dashboard/src/app/dashboard/memories/SuggestedMemories.tsx`; modify `MemoriesList.tsx`; test with vitest.

- [ ] **Step 1:** Failing test: pending candidates render with evidence + buttons; reject uses AlertDialog.
- [ ] **Step 2:** Run vitest filter → FAIL.
- [ ] **Step 3:** Implement component + API calls; wire into memories page.
- [ ] **Step 4:** `pnpm --filter eling-dashboard exec tsc --noEmit` and vitest filter → PASS. Never `next build` with dev server running.

## Verification

- Changed-file tests only in Tasks 1–5; per-project tsc + vitest in Task 6.
- Live: in-app chat with a durable preference → pending candidate → approve → memory searchable. Do not commit before user approval.

## Self-Review Notes

- Extraction is off critical path; no new provider abstraction beyond existing config.
- Reject/approve are explicit; store stays clean even if the model overproduces.
- No change to `recallLimit`, `projectDigest`, or canonical-root resolver.
