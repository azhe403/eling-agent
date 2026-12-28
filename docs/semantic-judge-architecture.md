# Eling Memory Semantic Judge Architecture & Flow

This document details the architecture, execution pipeline, and design rationale of the **Semantic Judge (LLM)** within the Eling memory save pipeline (`memory_save`).

---

## 1. Problem Statement & Motivation

Prior to the Semantic Judge, Eling relied strictly on bag-of-words heuristic similarity algorithms (blending the *Sørensen–Dice coefficient* and *Max Containment* in `MemorySimilarity`):

1. **Long Rewritten Memories Fragmented into Duplicates:**
   When an existing long memory was revised or rewritten with different wording (e.g., updating commit message guidelines from two paragraphs to one), the token intersection ratio dropped drastically (measured at ~0.46 similarity, below the 0.60 threshold). Consequently, the system erroneously created a duplicate memory (`Created`) rather than updating the existing one.
2. **Opposite Meanings Merged Silently (Silent Data Loss):**
   Opposing statements that shared almost identical vocabulary (e.g., `"User prefers dark mode"` vs. `"User prefers light mode"`) produced an exceptionally high heuristic similarity score (**0.75**). The heuristic blindly treated them as near-duplicates and merged them in-place, silently overwriting the user's prior preference without understanding that the directives were contradictory.

### Solution: Heuristic as Retriever, LLM as Semantic Judge
- **FTS / Heuristic Retrieval** is demoted to a fast, exhaustive **Retriever (coarse filter)** that narrows candidates with shared context in milliseconds.
- **Semantic Judge (LLM)** acts as the authoritative **Judge (qualitative decider)** determining whether an incoming memory represents a revision, a contradiction, or an independent topic.

---

## 2. End-to-End Pipeline Diagram (`memory_save`)

```
                      memory_save (Incoming Memory)
                                   │
                                   ▼
             [Stage 1: Exact Match Check (100% Identical?)]
                                   │
                  ┌────────────────┴────────────────┐
                  │ YES                             │ NO
                  ▼                                 ▼
         [Update In-Place]                [Stage 2: FTS Recall Retrieval]
         (No LLM call)                    (Porter + Trigram, Filter Type & Status)
                                                    │
                                   ┌────────────────┴────────────────┐
                                   │ 0 Candidates                    │ Candidates Found (C1..Cn)
                                   ▼                                 ▼
                            [Create Memory]               [Stage 3: Assemble Judge Prompt]
                            (No LLM call)                 (C0 = Incoming, C1..Cn = Candidates)
                                                                     │
                                                                     ▼
                                                          [Stage 4: Polly Resilience Pipeline]
                                                          ├─ Attempt 1 (10s timeout)
                                                          └─ Attempt 2 (15s timeout)
                                                                     │
                                   ┌─────────────────────────────────┴──────────────────┐
                                   │ SUCCESSFUL VERDICT                                 │ EXHAUSTED / TIMEOUT / CIRCUIT OPEN
                                   ▼                                                    ▼
                     [Stage 5: Execute Verdict]                             [Stage 6: Heuristic Fallback]
           ┌───────────────────────┴───────────────────────┐                (Degrade to heuristic decision,
           │ Unrelated / Target None                       │ Revision /      log exact failure reason in response)
           ▼                                               │ Contradiction
    [Create Memory]                                        ▼
    (Record judge reason)                         [Update Target In-Place]
                                                  (Union tags, preserve previousContent,
                                                   record verdict & confidence in reason)
```

---

## 3. Pipeline Stages in Detail

### Stage 1: Exact Match Short-Circuit
- Before making any network calls or invoking search, content is normalized (`Trim()` and case-insensitive check).
- If an active memory with identical content already exists, it is updated in-place immediately, avoiding unnecessary token usage and latency.

### Stage 2: FTS Recall Candidate Retrieval
- If not an exact match, the incoming memory's content is executed as an FTS query against the SQLite search index (**Full-Text Search** using *Porter Stemmer* and *Trigram* layers).
- Candidates are filtered to match the incoming record's `MemoryType` and `Active` status.
- Up to the top 5 relevant candidates are retrieved.
- **Cost Guard:** If recall returns 0 candidates (no topically related memories in the store), the system immediately proceeds to **`Created`** without invoking the judge.

### Stage 3: Structured Prompt Assembly & Wire Format
Candidates are labelled with short ordinal tags so the model is not burdened with echoing 26-character ULID strings:
- `C0`: The incoming memory being saved.
- `C1 .. Cn`: Existing candidate memories from recall.

The model is instructed to output strictly structured JSON:
```json
{
  "relation": "revision",
  "confidence": 0.95,
  "reason": "C0 updates timeout rules on C1 with escalating attempt configuration.",
  "target": "C1"
}
```

Available relations:
| Relation | Semantic Meaning | System Action |
|---|---|---|
| `identical` | Exact same meaning and guidance | Update in-place into target |
| `revision` | Refines, updates, or clarifies existing guidance | Update in-place into target |
| `contradiction` | Directly conflicts with or reverses existing guidance | Update in-place into target |
| `superset` | Incoming memory contains existing guidance plus more | Update in-place into target |
| `subset` | Incoming memory is a narrower version of existing guidance | Update in-place into target |
| `unrelated` | Distinct topic with no directive relationship | Create as an independent memory |

### Stage 4: Polly Resilience Pipeline (Escalating Timeouts)
For an API provider, invocations are orchestrated through Polly v8. A Claude Code provider is not wrapped in this pipeline: it is one isolated process call, stopped at its timeout (default 20s, see §4), with no retry.
1. **Escalating Attempt Timeouts (API providers):**
   - **Attempt 1 (10s by default):** Comfortably covers normal provider inference latency (~3.5s - 5.5s) on the first try without premature cutoffs. The timeout is `timeoutSeconds` when set.
   - **Attempt 2 (1.5x the first, 15s by default):** Provides an extended fallback attempt if the provider experiences transient queuing or network latency.
2. **Backoff Delay:** Exponential backoff (200ms -> capped at 1s) between attempts.
3. **Circuit Breaker:** If 5 consecutive operations fail, the circuit opens for 30 seconds. Subsequent saves fail-fast (0ms) to fallback without hammering a degraded endpoint.
4. **Outer Fail-Safe Budget (`JudgeTimeout`):** Configured with a default of **30 seconds** in `SmartSaveOptions` as an overarching cancellation deadline.

### Stage 5: Verdict Execution
- If the verdict is `revision`, `contradiction`, `identical`, `superset`, or `subset` with a valid candidate target:
  - The target's content is updated in-place with the incoming content.
  - Tags are combined via union.
  - Previous content is retained in `previousContent` on the result.
  - The model's reasoning is recorded in `reason` (e.g. `"judge: contradiction into '01m4be...' (confidence 0.95) - ..."`).
- If the verdict is `unrelated` (or target is `none`):
  - A new memory is saved with `action: "created"`.

### Stage 6: Safe Heuristic Fallback
If Polly retries are exhausted or the provider is unreachable:
- The system **never aborts the save** and **never disables deduplication entirely**.
- The operation degrades safely to the historical heuristic similarity score, with the specific failure cause documented in `reason`:
  `"judge-failed: timed out after 20s; fell back to the heuristic decision"` or
  `"judge-failed: BrokenCircuitException: ...; fell back to the heuristic decision"`.

### Stage 7: Agent Review (no verdict available)
When no judge ruled on the save - none is configured, it failed or timed out, or it had no candidate of the same type - the response carries `reviewCandidates`, so the calling agent, itself an LLM, takes the judge's place:
- Up to 5 related active memories from the same FTS retrieval and the same scope, of **every** type, without the memory just saved. Each has `id`, `type`, `updatedAt` and `content` (cut at 1000 characters, then `contentTruncated: true`).
- `reviewHint` states the next step: ignore unrelated candidates, and merge a duplicate or conflicting one with `memory_maintenance` `consolidate`, where the newer guidance wins. The absorbed memories become `Superseded` and leave recall.
- The save itself never waits for the review. An agent that ignores the candidates loses no data; the overlap just stays.
- An exact match and a judge verdict carry no candidates. The built-in agent gets none either, because it has no `memory_maintenance` tool.

Candidates are matched by words, so the same rule written in two languages can still be missed.

---

## 4. Configuration & Credential Isolation

The judge does not hold an endpoint or key of its own. It points at a **saved AI provider** (an API provider or a Claude Code provider, from the AI Providers list) plus one of that provider's models. Its settings are persisted per-user:
📁 `~/.config/eling/config/semantic-judge.json`
*(On Windows: `C:\Users\<username>\.config\eling\config\semantic-judge.json`)*

```json
{
  "enabled": true,
  "providerId": "01hz...",
  "model": "model-name",
  "timeoutSeconds": 10
}
```

- `providerId` names a provider in the AI Providers file, which is separate from the active chat's provider. `timeoutSeconds` is optional; when absent, the default of the provider kind applies (10 s for an API provider, 20 s for Claude Code).
- A removed or disabled provider, or a missing model, makes the judge report "not configured" with a reason (`GET /api/judge/config`, field `problem`). Saves keep working: they fall back to the heuristic, as in Stage 6.
- The Judge page of the dashboard and the desktop Judge view choose the provider and model from the same lists as the AI Providers settings. The test button runs one real judge call with two made-up records and saves nothing.

### Migration from the older file
Earlier versions stored `baseUrl`, `model` and `apiKey` in this file. On start the store moves them into an API provider named `Semantic judge`:
1. It looks for an existing `Semantic judge` API provider with the same address and key first, so a repeated run reuses it instead of adding a second one.
2. Only after that succeeds, the file gets `providerId` and loses `baseUrl` and `apiKey`. A failed move (for example an address that is not a web address) keeps the values in the file and tries again on the next start, so nothing is lost.
3. The key is never written to a log; the migration logs only the exception type.

### Claude Code isolation
A Claude Code provider runs the program once per save, with everything that could add context or side effects switched off (`ClaudeCodeJudgeArguments`):
- `--print --output-format json --json-schema ...` with the judge's own `--system-prompt`, and the made-up or real record on stdin.
- `--tools ""` (no tools), `--strict-mcp-config` (no MCP servers), `--setting-sources ""` (no user or project settings, hooks included), `--disable-slash-commands`, and `--no-session-persistence` (no saved session).
- `--bare` is **not** used: it would stop the subscription sign-in from being read.
- The process starts from the folder of the program, never from a project; the environment drops inherited Claude session variables and disables auto memory and background tasks.
- Claude Code is started through the same program resolution as the chat provider (`ClaudeCodeLocator`). Eling never reads or writes Claude credentials.
- The call is stopped when its timeout passes. The structured answer is read from the JSON envelope and is never logged, because it can echo memory text.

### Security & Architecture Principles:
1. **Git Isolation:** Stored in the user's home configuration directory (`~/.config/eling`), **never** inside a project `.eling/` folder, ensuring API keys cannot be accidentally committed to source control. The key itself lives in the AI Providers file in the central agent directory, which is not in any project either.
2. **Domain Separation:** The judge keeps no state of Eling Desktop's `agent-provider.json`; it reads the AI Providers file that the MCP server and the dashboard share, so the headless MCP server does not depend on desktop application state.
3. **Auto-Template:** If the configuration file is missing or deleted, the backend automatically scaffolds a clean, indented template on startup.
4. **Credential Redaction:** API keys are never exposed in log outputs or API responses (judge views report only the provider's name, kind and a problem text). Outgoing error strings from providers are automatically sanitized to mask tokens and authorization headers.

---

## 5. Observability & Telemetry

### Inspecting `memory_save` Responses:
Check the `reason` property in the response:
- `judge: <relation> into '<id>' (confidence <score>) - <reason>`: Judge successfully evaluated and resolved the relationship.
- `judge-failed: <error detail>; fell back to the heuristic decision`: Judge timed out or encountered an error; fallback heuristic was applied.
- `new-memory: judge enabled, no candidate to judge`: FTS recall found no candidates; memory was created without calling the LLM.
- `reviewCandidates` / `reviewHint` present: no judge ruled on these memories, so the calling agent should (Stage 7).

### Reading Runtime Logs:
Backend logs are streamed to the central log directory:
📂 `~/.local/share/eling/logs/backend.log`

To monitor judge events in real time:
```powershell
Get-Content "$env:USERPROFILE\.local\share\eling\logs\backend.log" -Wait -Tail 30 | Select-String "Judge"
```
Example log output:
```text
[DBG] Judge calling model=google for 4 candidate(s) of type "Note"
[INF] Judge attempt 1 failed (TimeoutException); retrying with next timeout
[INF] Judge verdict "Revision" confidence=0.95 target=01m4be9j... after 8708 ms (4 candidate(s))
[INF] Saved memory '01m4be9j...' with action '"Updated"' (judge: revision into '01m4be9j...' ...)
```

---

## 6. Recall Summaries (judge reuse)

The same provider-backed judge also digests memory for the **recall** path. When `recall` surfaces more relevant hits than `recallLimit`, the overflow is indexed per memory type, and the judge adds a prose digest: `ProviderSemanticJudge` implements `ISemanticSummarizer` alongside `ISemanticJudge`, sharing the config store, the Polly pipeline, and the circuit breaker — one configured provider, two callers. The exception is a Claude Code provider: it is used for saves only, and a recall summary never starts the Claude Code program; the overflow is then indexed without paragraphs. The register-time rationale is identical to §4: the judge is a per-user setting, decoupled from the Desktop agent gateway.

Two contracts, deliberately different shapes:

| | Save judging | Recall summary |
|---|---|---|
| Input | incoming record + candidates | overflow memory records (M1..Mn) |
| Output | strict JSON verdict | prose paragraphs, no paragraph-count cap |
| Failure | heuristic decision, `judge-failed: ...` in `reason` | index without paragraphs, `note` in `recallSummary` |
| Budget | `SmartSaveOptions.JudgeTimeout` | same budget, per recall call |

Both share the rule that the external boundary never breaks the operation: the save falls back to the heuristic decision, the recall keeps the index from `RecallSummaryIndex`. The response field `source` tells the two apart (`judge` vs `heuristic`), and `summarizeOverflow: false` skips the judge entirely for latency-sensitive calls.
