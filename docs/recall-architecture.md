# Eling Recall Architecture & Flow

This document details the complete recall architecture in Eling, combining the strategic Quality Gate policies for AI agents and the internal 3-layer search engine mechanism.

---

## 1. Agent-Side Strategic Flow (Loop Policy & Quality Gate)

To prevent context bloat and empty retrieval loops, all agents interacting with Eling follow a standardized quality gate: **Target Baseline $\ge 3$, Retry if $\le 2$, Hard Cap at 3 Attempts**.

```
                      [User Turn / Prompt Input]
                                  │
                                  ▼
      Is it Turn 1 (Session Start) OR has Context/Topic Shifted?
                                  │
                 ┌────────────────┴────────────────┐
                 │ NO                              │ YES
                 ▼                                 ▼
       [Answer Directly with              [Initiate Recall Cycle]
         Active Context]                           │
                                                   ▼
                                         [Hop 1: Initial Query]
                                         context.topics=['term1', 'term2']
                                                   │
                                                   ▼
                                      Retrieved Items >= 3?
                                                   │
                                  ┌────────────────┴────────────────┐
                                  │ YES (Meets Baseline)            │ NO (<= 2 Items)
                                  ▼                                 ▼
                         [Recall Complete]              Is this Attempt #3?
                         Proceed to Execution                       │
                                                   ┌────────────────┴────────────────┐
                                                   │ YES (Hard Stop)                 │ NO
                                                   ▼                                 ▼
                                          [Accept Available                 [Hop 2 / Hop 3: Retry]
                                           Context & Proceed]               Expand with associative terms/tags
                                                                                     │
                                                                                     └───► Loop back to check
```

### Strategic Rules:
1. **Target Baseline ($\ge 3$ Items):** A recall is considered complete and sufficient as soon as it retrieves at least 3 relevant items in `recallMemories`. The agent proceeds immediately.
2. **Retry Trigger ($\le 2$ Items):** If fewer than 3 memories return, the agent must retry using broader, synonymous, or associative topics (e.g. expanding `['pre-commit']` to `['git', 'commit', 'hygiene']`).
3. **Hard Cap (3 Hops Max):** An agent must **never** execute a 4th recall on the same topic. If after 3 attempts the count remains $\le 2$, the agent accepts that the repository has limited stored entries on that subject and moves on.
4. **Session-Start Breadth:** The first-turn recall is never anchored solely on the opening message's subject. Sweep broadly — the opening message's topics plus standing rules and preferences, standing decisions, lessons and known gotchas, workflow/repo conventions, and recently touched work — and pass them with the canonical shape `context: { topics: [...] }` (a top-level `topics` alias is also accepted). The breadth floor is server-enforced: every recall response includes `standingMemories`, a topic-independent baseline of standing rules/preferences, decisions, and lessons (current-project first, then most recently updated, capped), so even a narrow topic call still carries the consistency spine.
5. **Zero-Result Self-Check:** A session-start call that returns `stats.recallCount == 0` is a failed call, not an empty world: the topics were passed in a shape the tool ignored, or nothing matched. Re-issue with the nested `context.topics` shape and broader terms (bounded by the Hard Cap) before answering.

---

## 2. Engine-Side Search Pipeline (3-Layer FTS5 + Adaptive Fallback)

When `recall` or `memory_search` is called, `SqliteMemoryIndex` and `RecallService` execute a multi-tier search process:

```
                          1. Raw Query Topics
                                  │
                                  ▼
                     2. Normalize Tags & Tokens
                     (Split -_./\|, lowercase, dedup)
                                  │
                                  ▼
                   3. PHASE 1: Precision Search (AND)
                   - Porter Table : "term1" "term2"
                   - Trigram Table: "term1" "term2" (length >= 3)
                                  │
                                  ▼
                     Combined Unique Matches >= 3?
                                  │
                 ┌────────────────┴────────────────┐
                 │ YES                             │ NO (< 3)
                 ▼                                 ▼
      [QueryMode = "and"]                4. PHASE 2: Adaptive Fallback (OR)
      Keep Precision Hits                - Porter Table : "term1" OR "term2"
                 │                       - Trigram Table: "term1" OR "term2"
                 │                       [QueryMode = "or-fallback"]
                 │                                 │
                 └────────────────┬────────────────┘
                                  │
                                  ▼
                    5. Merge & Relevance Ranking
                    - Porter Score  = -BM25 rank * 1.0 (Primary)
                    - Trigram Score = -BM25 rank * 0.4 (Typo/Substring)
                    - Total Rank    = PorterScore + TrigramScore
                    - MatchedVia    = ["porter", "trigram"]
                                  │
                                  ▼
                    6. Hydration & Response Assembly
                    - Scoped search resolution (Project vs Global)
                    - Hydrate full markdown files
                    - Bundle with recentMemories (10 latest) + Intentions
```

---

## 3. Search Layer Responsibilities

| Layer | Technology | Primary Responsibility | Example Match |
|---|---|---|---|
| **Layer 0** | Tag Normalizer | Splits concatenated words and standardizes case | `git-hygiene` $\rightarrow$ `["git", "hygiene"]` |
| **Layer 1** | FTS5 Porter | Stemming & root-form semantic word matching | `hygienic` matches `hygiene` |
| **Layer 2** | FTS5 Trigram | Substring and typo-tolerant character matching | `loma` matches `diplomatic`, `hygene` matches `hygiene` |
| **Orchestrator** | AND $\rightarrow$ OR Fallback | Starts strict for high precision; expands automatically to avoid empty results | Multi-topic queries return relevant unions instead of 0 hits |
| **Scorer** | Weighted BM25 | Combines layer signals and ranks best multi-word overlaps at the top | Exact matches rank #1, partial matches follow |

---

## 4. Memory Entries in the Response

Each memory is sent as:

```json
{
  "id": { "value": "01m1ms7k9hq9rarbmqaf7yy9wk" },
  "type": "Preference",
  "content": "[Eling project] ALWAYS RUN GIT HYGIENE AT THE START OF EVERY CODE REVIEW...",
  "tags": ["code", "review", "hygiene", "pre", "commit", "git"],
  "createdAt": "2026-09-03T15:15:24+00:00",
  "updatedAt": "2026-09-03T15:15:24+00:00",
  "source": null,
  "scope": "global"
}
```

* **No search diagnostics**: the list order is the ranking. `matchedVia`, `porterScore`, `trigramScore` and `queryMode` stay internal to `RecallHit`. There is no `status` either, because recall returns active memories only.
* **Each memory once**: a memory in `recallMemories` is not repeated in `standingMemories`, and one in either is not repeated in `recentMemories`. `stats.recentCount` counts what `recentMemories` lists.
* `standingMemories` are not search hits but a topic-independent baseline of standing rules/preferences, standing decisions, and lessons (current-project first, then most recently updated, capped), so a narrow topic call still surfaces the consistency spine.

**Result size.** Claude Code writes a tool result over 50,000 characters to a file and shows the model only its first 2 KB, unless the tool declares its own limit. `recall` declares `_meta["anthropic/maxResultSizeChars"] = 100000`. That covers a call with `recallLimit: 20` up to roughly 850 memories, while an unlimited recall of a large store still goes to a file instead of flooding the context. Other clients ignore the entry.

---

## 5. Project-Scope Posture (`projectScope`)

`recall` also returns a `projectScope` block describing whether onboarding applies, so the agent does not have to prompt repeatedly:

```json
"projectScope": {
  "posture": "uninitialized",
  "policy": "ask",
  "adoptable": true,
  "initialized": false,
  "headRoot": null
}
```

* `posture`: `own-scope` | `ancestor-scope` | `uninitialized` | `user-home`.
* `policy`: resolved machine-local policy — `ask` (offer consent-gated onboarding when adoptable) or `disabled` (project scope off; use `scope=global`).
* `adoptable`: true only when the workspace is not the user home, has no own scope, and policy is `ask`.
* `initialized` / `headRoot`: scope-chain facts.

The policy lives at `~/.config/eling/config/project-policy.json` and is managed with the `memory_project_scope_policy` MCP tool. Timestamps are intentionally not part of this block; they are returned by `memory_project_status` and the policy tool. See `docs/superpowers/specs/2026-09-11-project-scope-policy-design.md`.

---

## 6. Overflow Summary (`recallSummary`)

`recallLimit` used to end the story: the search asked for at most N hits, so relevant items ranked N+1 and beyond never left the FTS layer — present in the store, invisible to the agent. The recall service now fetches every matching hit beyond the limit; the top N still arrive in full as `recallMemories`, and every other hit is listed as one line instead of skipped.

```json
"recallSummary": {
  "itemCount": 314,
  "summarizedCount": 314,
  "source": "heuristic",
  "typeGroups": [
    { "type": "Preference", "count": 218, "items": ["<id> <excerpt>", "..."] },
    { "type": "Fact", "count": 20, "items": ["<id> <excerpt>"] }
  ],
  "note": "judge not configured; index only"
}
```

* `typeGroups`: always present when there is overflow. Order is Preference, Decision, Lesson, Fact, Note, and relevance order is kept inside a group. **Every** overflowing memory is listed, because an agent that cannot see a memory saves a duplicate of it. Only the excerpt is bounded: 150 characters for the 50 best-ranked hits, 60 for the rest. The full text comes from `memory_get`.
* `itemCount` / `summarizedCount`: how many overflow hits there are and how many the index lists. Memories already present in `standingMemories` or `recentMemories` are not repeated.
* `paragraphs`: theme-grouped prose, present only when the semantic judge wrote it; `source` is then `judge`, otherwise `heuristic`.
* `note`: why there are no judge paragraphs - judge not configured, timed out, returned nothing usable, or failed.
* `summarizeOverflow: false` skips the whole summary for minimum latency.

Archived and superseded hits do not count toward `recallLimit`: when they take slots in the first search, the list is topped up from the full result before the overflow is built.

Measured on a store of 397 active memories with eleven broad topics and `recallLimit: 20`: the whole response is about 51,000 characters, 32,000 of them the index. The size still grows with the store, by roughly 90 characters per memory.

The index (`RecallSummaryIndex`) and the judge's prompt (`RecallSummaryPrompt`) are pure functions, unit-tested without a provider. See `docs/semantic-judge-architecture.md` §6 for the shared-judge rationale.
