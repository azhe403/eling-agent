# Memory Extraction — Conversation → Candidate → Approval

- **Date:** 2026-11-29
- **Status:** Draft — pending user approval
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `Eling.Backend.Tests`, `Eling.Core.Tests`, `eling-dashboard`
- **Extends:** `docs/superpowers/specs/2026-11-27-memory-digest-design.md` for the scope/retrieval model; does not change recall ranking.

## 1. Intent

A web-based assistant exposes memory management as a loop: durable information is extracted from conversation, shown as candidates, approved or rejected by the user, and only accepted entries are recalled. Eling already has storage, scopes, CRUD, audit, and a dashboard memories page, but no automatic step from a chat turn to a memory candidate. This spec defines that extraction layer.

The key rule: **extraction never writes an Active memory directly.** It writes a candidate record that a human (or explicit tool call) must approve. This keeps the store from filling with chat residue and respects the existing standing rule that memories must be self-contained conventions, decisions, or facts — never quoted dialogue.

## 2. Goals

1. After an agent chat turn, propose 0–N memory candidates from the conversation.
2. Candidates are reviewable, editable, approvable, and rejectable from the dashboard.
3. Approved candidates become normal memories in an explicit scope, going through the existing `memory_save` path (smart-save merge included).
4. Extraction degrades silently when no provider is configured; it never fails a chat turn.
5. Every candidate records provenance: chat id, workspace, and turn timestamp.

## 3. Non-goals

- Auto-approving candidates (no silent memory writes).
- Embeddings or a new vector store — reuse `ISemanticJudge`/provider config.
- Changing recall ranking, `recallLimit`, or `projectDigest` in this spec.
- Extracting from MCP sessions (OpenCode/Code Mode); scope is the in-app agent chat first.
- Storing raw chat text in candidates beyond the minimal evidence snippet needed for review.

## 4. Shape

### Candidate record
- `Id` (ULID), `Content`, `Type` (Fact/Preference/Decision/Lesson/Note), `Tags`, `SuggestedScope` (`project-local`/`project`/`global`), `Evidence` (short quote or summary), `ChatId`, `Workspace`, `CreatedAt`, `Status` (`Pending`/`Approved`/`Rejected`).
- Persisted in a machine-local JSON store under the user data dir, alongside chats — not in the memory store, so it never enters recall or FTS.

### Extraction service
- `IMemoryExtractionService.ExtractAsync(ChatRecord chat, CancellationToken)` → candidates.
- Uses the configured provider through a new pure prompt helper (mirrors `JudgePrompt`/`RecallSummaryPrompt`): instruct the model to emit JSON with only durable rules, decisions, preferences, or facts; reject temporary chatter; never invent.
- Provider failure/unconfigured → empty list + one warning log. No exception reaches the chat endpoint.
- Deterministic post-filter: drop empty content, cap candidate count per turn, drop candidates near-identical to an existing Active memory using `MemorySimilarity.CalculateSimilarity` (the same helper maintenance uses).

### Hook point
- `AgentTurnService.RunTurnAsync`: after the final response is appended to the chat and before `TurnDone` is emitted, call the extraction service fire-and-forget style with a bounded timeout. Catch everything. Extraction must never delay or break the user-visible turn.

### Storage & API
- `ICandidateStore` with `ListAsync`, `SaveAsync`, `UpdateStatusAsync`, `DeleteAsync`.
- Minimal API group `/api/memory/candidates`: `GET /`, `POST /{id}/approve`, `POST /{id}/reject`, `PATCH /{id}` (edit content/type/tags/scope before approving).
- Approve calls the existing scoped save path with the chosen scope, then marks the candidate Approved and broadcasts a memory-change event.

### Dashboard
- New "Suggested memories" section on `/dashboard/memories` (or a tab if the page grows): list pending candidates with evidence, scope badge, edit/approve/reject buttons. Uses the existing `AlertDialog` convention for reject confirmation.

## 5. Verification

TDD, per-csproj tests only:
- Prompt parse tests: valid JSON → candidates; malformed → empty; chatter-only → empty; near-duplicate filtered.
- Candidate store tests: save/list/status transitions; no candidate enters memory FTS before approval.
- Approve test: creates a memory in the requested scope via the scoped save path; candidate status flips; reject leaves memory count unchanged.
- Hook test: extraction failure does not change `TurnResponse`.

Live check: send one in-app chat turn containing a durable preference, confirm a pending candidate appears, approve it, confirm it becomes a searchable memory.

## 6. Risks

- LLM extraction can overproduce trivial "memories"; the strict prompt + near-duplicate filter + human approval are the mitigation.
- Provider cost/latency on every turn; cap per turn and keep extraction off the critical path.
- Candidate store is machine-local; another user on the same machine sees the same candidates — acceptable for this single-user local product.
