# Memory Digest — One Readable State from Memories and History

- **Date:** 2026-11-27
- **Status:** Draft — pending user approval
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `Eling.Backend.Tests`, `Eling.Core.Tests`, `eling-dashboard`
- **Extends:** `docs/superpowers/specs/2026-11-27-memory-maintenance-advisory-detection-design.md` — supersedes its output contract: maintenance findings become ingredients for the digest, not the primary artifact a human has to triage. Plan to be written via `writing-plans` after approval.

## 1. Intent

The memory store is a set of small, self-contained facts — good for retrieval, bad to read as a whole. The maintenance work exposed 19 overlap groups, stale active rules, and contradictions, but handing a human a list of finding IDs is the wrong interface. The user's direction is: **export the collection into one readable summary document and keep only pointers in memory**, using the already-approved convention that a collection of memories forming a workflow lives in a doc while memory holds the reference.

The audit change trail already records every `memory_save` / `memory_delete` with before-and-after snapshots. That history answers "what changed", so the digest can carry both a current-state snapshot and a change section, instead of requiring the reader to reconstruct either.

## 2. Shape of the artifact

One Markdown doc, `docs/memory-digest.md`, regenerated on demand (never edited by hand):

1. **Snapshot** — active rules, decisions, facts and lessons grouped by theme, written as guidance a reader can follow. Counts per theme and per scope.
2. **Needs review** — the advisory output of maintenance: duplicate/near-duplicate groups, contradictions, stale active entries. Each item names the involved memory IDs and why it was flagged; nothing is resolved automatically.
3. **Since last digest** — entries from the audit change trail between the previous digest timestamp and now: created, deleted, updated, with a one-line before/after summary. Read from the existing `IAuditIndex`; no new log format.
4. **Pointers** — table of digest sections → source memory IDs, so a reader can trace any paragraph back to the exact memories.

Under the earlier convention, a theme that is a repeatable procedure is exported to its own doc under `docs/workflows/`; the digest links to it and the corresponding memory becomes a short pointer containing the trigger words plus the doc path and DocId. Recall must still fire, so a pointer is never a bare URL.

## 3. Generation pipeline

1. **Collect** active memories for the requested scope (project-local / project / global / merged) via `IScopedMemoryService`.
2. **Group** deterministically: by type + tags + blended similarity (`MemorySimilarity.CalculateSimilarity`, threshold 0.60) plus transitive closure. No embeddings. This is the same shortlist maintenance already computes; do not maintain two copies of the logic — extract a shared helper.
3. **Classify** (optional, opt-in): `ISemanticJudge` names each group's theme and labels `Identical` / `Revision` / `Superset` / `Contradiction`; unavailable or failing judge falls back to heuristic labels and a note, never an empty digest.
4. **Render** the Markdown with a pure function from a snapshot model; write via the Eling doc tools. Regeneration replaces the doc content, keeping its DocId.
5. **Pointer pass** for workflow groups only: replace the group of source memories with one short pointer memory per the approved convention. Requires explicit approval; never automatic.

## 4. Relationship to maintenance

The maintenance spec stays the source of truth for candidate detection and the no-auto-merge policy. This spec changes what happens to those candidates: they are rendered into section 2 of the digest instead of being returned as a bare finding list. `memory_maintenance` gains a `digest` operation that runs detect → render in one call; its existing operations remain available for machine consumers.

## 5. Non-goals / anti-goals

- No auto-merge, auto-delete, or status change of any memory from digest generation.
- No change to `recall` payload shape; agents keep using recall at runtime.
- No new embedding store, new provider, or new audit format.
- No scheduled background writes: the digest is generated on demand. A scheduled task may be added later if the user asks.
- No hand editing of the generated doc; edits are lost on the next run.

## 6. Constraints

- All repo artifacts in English; chat in Indonesian.
- No commit without explicit user approval; no worktree in this repo.
- Changed-file / LITE tests only, with isolated `--artifacts-path`; never run the full .NET suite concurrently with dashboard vitest.
- `.eling/memories/` stays accessible only through Eling MCP tools; the digest is an ordinary doc under `docs/`.
- The audit index has a known intermittent startup rebuild failure; a missing audit window must degrade to "history unavailable for this run", not abort the digest.

## 7. Verification

TDD, in `Eling.Core.Tests` and `Eling.Backend.Tests`:

- snapshot renderer groups a paraphrase pair and an extended-version pair into one theme at 0.60;
- contradiction and stale entries land in "Needs review" and change no memory status;
- the change section includes only entries inside the requested window; an empty/broken audit window yields a note;
- regeneration replaces doc content while preserving DocId;
- workflow pointer conversion is the only mutation path and requires an explicit approval flag;
- dry-run writes nothing.

Live check: generate the digest for this workspace, confirm the doc is readable through `doc_read`, and confirm the "Needs review" section contains the English-vs-Bahasa contradiction and at least one extended-fact group.

## 8. Risks

- A single digest over 740 memories can become long; cap per-theme paragraphs and link to workflow docs instead of inlining full procedures.
- Theme naming by judge can drift between runs; pin the judge prompt/version in the doc footer so a regenerated digest is comparable.
- The pointer pass removes nuance if applied too broadly; restrict it to the user-approved workflow groups, never to generic duplicates.

## 9. Implementation record (2026-11-28)

The generated digest is not a docs-catalog artifact: it lives at `DATA/eling/projects/<name>-<hash>/memory-digest.md` in the canonical `project-local` shard, beside `memories/` and `memory.db`. One digest serves every worktree of the same repo, which required fixing `CanonicalProjectRoot` to resolve the main worktree through `git rev-parse --path-format=absolute --git-common-dir` instead of `--show-toplevel`; the old probe made each worktree mint its own hash and shard. The earlier per-scope digest files under `docs/memory-digest*.md` were removed — they were local state in a tracked path.

Loading is via a new `projectDigest` section in the `recall` response (`ProjectDigestDto`: `path` + full Markdown `content`). `RecallTool` reads the file through an injectable `projectDigestReader` seam; missing or unreadable files omit the section without failing recall. Tests in `CanonicalProjectRootTests` and `RecallToolTests` cover the common-dir probe, shared shard, digest load, absence, and reader failure. Verification: 34/34 Core canonical/path/chain tests and 21/21 Backend recall tests passed with isolated `--artifacts-path`. The built `.bin-dev-a/eling-backend.dll` contains `projectDigest`; OpenCode may keep the old MCP tool schema for the active session until it reconnects, even after DevRelay emits `tools/list_changed`.

No commit was made; all changes remain in the working tree.
