# Recall Summary Type Groups

Status: Implemented 2026-12-24 with changes, see "Changes during implementation"
Owner: eling-agent

## Changes during implementation

The sections below describe the design approved on 2026-12-09. What shipped differs:

- **Index instead of copied content.** Copying every overflowing memory in full made one response about 249,000 characters. Each group now carries `items`, one `<id> <excerpt>` line per memory (150 characters for the 50 best-ranked, 60 for the rest). No memory is dropped. This reverses the non-goal on overflow references.
- **Judge output stays flat.** `paragraphs` remains, but only when the judge wrote it, next to the always-present `typeGroups`. The typed judge prompt, `MemorySummaryGroup` and the `MemorySummary` change were not built.
- **`RecallSummaryIndex` replaces `RecallSummaryFallback`.**
- **Overflow also skips `recentMemories`**, not only the standing baseline.
- **Fixed on the way:** archived and superseded hits used up `recallLimit` slots, which shortened the list and could hide the whole overflow.

## Intent

When `recallLimit` truncates topic recall, `recallSummary` digests the overflow. The digest
was a flat `paragraphs` array that mixed every memory type, so an agent could neither read nor
skip a whole category without scanning the prose. The summary now carries its paragraphs
grouped per memory type.

## Goals

- `recallSummary.typeGroups` replaces `paragraphs`: an array of `{ type, count, paragraphs }`
  in a fixed order (Preference, Decision, Lesson, Fact, Note, then any remaining type).
- The deterministic digest groups per type; the semantic judge is asked for type-headed
  sections that parse into the same shape.
- The standing baseline is excluded from the overflow digest, so one memory appears at most
  once in a recall payload.

## Non-goals

- `recallLimit: 0` as an "index only" mode. Current behavior is unchanged: no topic search,
  no summary.
- Structured overflow references (`id`, `tags`, `firstLine`) that would let an agent fetch
  details by id instead of reading the digest.

## Approaches

- **A - flat paragraphs by theme (previous).** Cheap, but type information is lost and the
  digest cannot be filtered.
- **B - `typeGroups` with paragraphs nested per type (chosen).** Deterministic grouping; the
  judge can follow the same contract; a consumer can skip a whole category.
- **C - materialize the overflow as temporary docs or skills.** Rejected: it duplicates an
  already addressable store (memories are retrievable by id), needs a new lifecycle for the
  temp artifacts, and misfits the semantics of both subsystems (docs are living documents,
  skills are repeatable procedures).

## Design

`RecallSummaryDto` keeps `itemCount`, `summarizedCount`, `source`, and `note`, and replaces
`paragraphs` with `typeGroups`:

```json
"recallSummary": {
  "itemCount": 764,
  "summarizedCount": 764,
  "source": "heuristic",
  "typeGroups": [
    { "type": "Preference", "count": 12, "paragraphs": ["[Preference] ..."] },
    { "type": "Fact", "count": 640, "paragraphs": ["[Fact] ...", "..."] }
  ],
  "note": null
}
```

- A new core record `MemorySummaryGroup(MemoryType Type, IReadOnlyList<string> Paragraphs)`
  is the shared shape; `MemorySummary` becomes `(IReadOnlyList<MemorySummaryGroup> Groups,
  string Source)`.
- `RecallSummaryFallback.BuildGroups` groups by type in the fixed order, keeps relevance
  order inside a type, and chunks three fragments per paragraph.
- `RecallSummaryPrompt` asks for sections headed by a line holding only `[Type]`; `Parse`
  returns typed groups, merges duplicate sections, and returns empty (unusable → heuristic
  fallback with a note) when text appears before the first header.
- `RecallService` removes overflow hits whose ids already appear in `standingMemories`.
