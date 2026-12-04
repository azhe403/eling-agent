# RCA: Docs Index Failures — rawText Rejection & SQLite Lock

**Period:** 2026-11-25 → 2026-11-27
**Severity:** Medium — document indexing incomplete for affected workspace
**Status:** Open — two distinct variants observed; neither fixed
**Scope:** This workspace (Production and Development). No client-workspace identifiers recorded.

**Identifier policy:** local filesystem paths, hostnames, client project names and usernames are redacted. Evidence uses process IDs, relative paths and method names only.

---

## Summary

`Error indexing file {File}` has appeared with two different exceptions on different days.

| Log day | Count | Exception | Call site |
|---------|-------|-----------|-----------|
| 2026-11-25 | 233 | `ArgumentException ... (Parameter 'rawText')` | `DocsService.ExtractReferences` |
| 2026-11-26 | 119 | same `rawText` exception | `DocsService.ExtractReferences` |
| 2026-11-27 | **11** | `SQLite Error 5: 'database is locked'` | `SqliteDocsIndex.GetSectionsAsync` |

The `rawText` signature has **0 records on 2026-11-27**; the active variant is now a SQLite lock.

## Variant 1: empty `rawText` (2026-11-25/26)

`DocRef`'s constructor calls `ArgumentException.ThrowIfNullOrWhiteSpace(rawText)` (`DocRef.cs:27`). The running build threw from `DocsService.ExtractReferences`, but that method does not exist in current source: a literal search across `src/` finds zero occurrences. Current code has `ExtractRefs` (`DocsService.cs:200–213`) with `if (string.IsNullOrWhiteSpace(raw)) continue;`, which should not throw. The running backend was therefore a stale binary (DevRelay slot issue). The 2026-11-27 absence of this signature is consistent with a later restart, though no restart was verified in this triage.

## Variant 2: SQLite database locked (2026-11-27)

`SqliteDocsIndex.OpenConnectionAsync()` (line 97/98) throws `Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 5: 'database is locked'` during `GetSectionsAsync` → `DocsService.ParseAsync` → `ScanAsync`. The affected file in the sample is a root-level Markdown file. This indicates concurrent writers/readers on the docs index database, likely from several backend processes scanning the same workspace at once, matching the multi-process contention seen in the port RCA. No retry or busy-timeout is configured on the connection.

## Evidence

- Counts from `backend.jsonl` via literal `contains = "Error indexing file"` (`filteredTotal`): 233 on 11-25, 119 on 11-26, 11 on 11-27. `contains = "rawText"` → 0 on 11-27.
- Latest records: `Level = Warning`, `ProjectId` = this workspace, `ProcessId = 23376`, `CorrelationId = -`.
- `doc_save` failing with `FOREIGN KEY constraint failed` (2026-11-24) did not recur in this window.

## Impact

- Markdown files are skipped by the indexer, leaving search and section relations incomplete.
- WARN noise, though the current rate is low (11/day).

## Resolution

1. For the lock variant, configure a busy timeout on SQLite connections and add retry with jitter around `OpenConnectionAsync`/`GetSectionsAsync`; serialize scans across processes where possible.
2. Confirm the running backend uses current source so `ExtractRefs` (with its whitespace guard) executes. Report the binary's source hash at startup.
3. Add regression tests for empty/whitespace backtick spans and for a concurrent scan while another connection holds a write lock.
4. Log a skipped file once at DEBUG with a relative path and reason rather than a full WARN exception per file.

## Prevention

- Make deployment report the running binary's source hash/commit.
- Add a startup self-check that the loaded `DocsService` method set matches the expected version.

## Related Issues

- Promotion port timeout RCA — concurrent multi-process startup is the likely cause of the SQLite lock contention.
- DevRelay stale-binary gotcha — explains the earlier `ExtractReferences` signature.
