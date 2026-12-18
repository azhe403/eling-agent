# RCA: Docs Watcher Overflow Drops File Events Without a Rescan

**Period:** 2026-11-25 (first recorded) → 2026-12-18 (recurring; 23 on 12-07 incl. 5 `Win32Exception (5): Access is denied` on a git worktree root, 8 on 12-08 full day, **42 on 12-09** full day, 43 on 12-10 full day, **11 on 12-11** full day, 14 on 12-12 full day, **14 on 12-13** full day, **33 on 12-14** full day, 35 on 12-15 full day, **62 on 12-16** full day, 8 on 12-17 full day, 21 on 12-18 to ~16:19. A sibling `CommitLeaseFileWatcher` logs the same `InternalBufferOverflowException` on the Eling data directory: 15 on 12-07, 1 on 12-08. A third sibling, `CodebaseWatcherService`, logs `Codebase watcher buffer overflow; triggering full incremental rescan.` **19 times on 12-09**, 28 on 12-10, 18 on 12-11, 3 on 12-12, 6 on 12-13 and 2 on 12-14, again on the same workspace root. `Docs rescan failed for {Root}; re-arming` (SQLite locked on the docs index) recurred: 5 on 12-15, 2 on 12-16.)
**Severity:** Medium — the docs index can go stale without any visible failure
**Status:** Open
**Scope:** Shared backend log; several workspace roots affected. Root paths are omitted.

**Identifier policy:** local paths, usernames and client workspace names are redacted. Evidence uses process IDs, method names and exception text only.

---

## Summary

`DocsDirWatcher` logs `Docs watcher error in {Root}` at WARN, almost always with `System.IO.InternalBufferOverflowException: Too many changes at once in directory`.

| Log day | `Docs watcher error` |
|---------|----------------------|
| 2026-11-24 | 0 |
| 2026-11-25 | 36 |
| 2026-11-26 | 63 |
| 2026-11-28 | 0 |
| 2026-11-30 | 74 |
| 2026-12-01, 17:19 snapshot | 323 (322 overflow, 1 `Win32Exception (5): Access is denied`) |
| 2026-12-01, full day | **334** |
| 2026-12-02, active file | **33** (active log, may include glued lines) |
| 2026-12-03, active file | **52** |

On 2026-12-03 the overflow records again come from a large shared repository-folder root. `Codebase watcher buffer overflow; triggering full incremental rescan` was at 0 on 2026-12-03, and `Docs rescan failed` at 2 (both `TaskCanceledException`).

The earlier snapshot numbers were inflated by concatenated log lines; the literal `"MessageTemplate"` filter counts per line. On 2026-12-02 the whole watched root produces an event storm; on 2026-12-01 the overflow records also belong to a shared parent-folder root containing many repositories.

2026-11-27 and 2026-11-29 were not checked. On 2026-12-01, 172 of the overflow records belong to a single aggregate parent-folder root that contains many repositories.

## Root cause

Confirmed from `DocsDirWatcher.cs`:

1. Each `FileSystemWatcher` watches a whole workspace root with `IncludeSubdirectories = true` and does not set `InternalBufferSize`, so it keeps the default 8 KB. Build output and dependency folders raise events too; the `.md` filter runs only after an event is delivered.
2. When the buffer overflows, Windows discards the pending events.
3. The `Error` handler only logs. It does not set `_dirty[root]`, which is the flag that makes the next drain tick run a full scan. In the code read for this pass, that flag is set when a watcher is first armed and by the re-arm path after a failed or already-running scan, not after a watcher error.

A Markdown change inside a discarded batch is therefore not indexed until something else triggers a scan. The codebase watcher handles the same overflow by running a full incremental rescan.

The single access-denied record has a different cause (a root that became unreadable) and was not investigated further.

## Related symptom

`Docs rescan failed for {Root}; re-arming` appeared 3 times on 2026-12-01, all cancellations (`OperationCanceledException` / `TaskCanceledException`). That path re-arms itself.

## Impact

- Docs search, listing and relations can miss changes with no error shown to the user. No specific stale document was verified.
- 323 WARN records in one day from this signature.

## Resolution

1. In the `Error` handler, set `_dirty[root] = 1` under `_sync` so the next tick runs a full scan. This is the correctness fix.
2. Raise `InternalBufferSize` (for example to 64 KB) to make overflow less frequent.
3. Avoid watching a parent root and its child roots twice, or filter the watcher to `*.md` where that does not lose directory renames.
4. Log the first overflow per root at WARN and repeats at DEBUG.

## Fix applied (2026-12-10, test-first)

1. **The `Error` handler now arms a scan.** `DocsDirWatcher.OnWatcherError` sets `_dirty[root]` under `_sync`, so a dropped event batch is followed by a full scan on the next tick. This was resolution item 1, the correctness fix.
2. **Overflow warnings are rate-limited.** A new `Eling.Core.Logging.RepeatLogLimiter` allows one WARN per key per hour (injectable `TimeProvider`); repeats go to DEBUG. The limiter is shared by all three watchers that overflow on the same workspace roots: `DocsDirWatcher` (keyed per root), `CommitLeaseFileWatcher`, and `CodebaseWatcherService` (which already queued a rescan; its request flag is still always set).
3. Message templates are unchanged, so existing log filters keep matching.

Tests: `RepeatLogLimiterTests` (3), `DocsDirWatcherTests.WatcherError_ArmsAFullScanAndWarnsOncePerWindow`, `CommitLeaseFileWatcherTests.WatcherError_FlagsDirtyAndWarnsOncePerWindow`, `CodebaseWatcherOverflowLogTests` - each watchable test was red before the change. `Eling.Core.Tests` **1323/1323** and the backend suite ran separately (see the triage summary for the final count).

Still open: raising `InternalBufferSize` for the docs watcher (it keeps the 8 KB default; the codebase watcher uses 64 KB), and avoiding watching a parent root and its children twice.

## Prevention

- Test that raises the watcher error event and asserts a full scan runs on the next tick.

## Related Issues

- `2026-11-25-docs-index-failures.md` — indexing exceptions inside a scan; a different failure point.
