# RCA: Codebase Index Writes Fail With SQLite Database Locked

**Period:** 2026-12-11 (first recorded; 6 ERROR on that full day) → 2026-12-16 (recurring, sparse)
**Severity:** Medium — codebase indexing writes are dropped when another backend process holds the index database; the only ERROR-level family on 2026-12-11
**Status:** Open
**Scope:** Shared log; this workspace's codebase index, written by several backend processes at once. Identifiers reduced to correlation ids.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses process IDs, method names and exception text only.

---

## Summary

```
Codebase watcher batch index failed.
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 5: 'database is locked'
   at Eling.Core.Codebase.SqliteCodebaseIndex.ReplaceChunksAsync(...)
   at Eling.Core.Codebase.CodebaseIndexService.IndexAsync(...)
   at Eling.Backend.Bootstrap.CodebaseWatcherService.DrainAsync(...)
```

and

```
Codebase watcher {Reason} failed.   (Reason = startup catch-up)
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 5: 'database is locked'
   at Eling.Core.Codebase.SqliteCodebaseIndex.ReplaceChunksAsync(...) SqliteCodebaseIndex.cs:194
   at Eling.Core.Codebase.CodebaseIndexService.IndexAsync(...) CodebaseIndexService.cs:250
   at Eling.Backend.Bootstrap.CodebaseWatcherService.RunFullIncrementalPassAsync(...) CodebaseWatcherService.cs:329
```

| Log day | Count |
|---------|-------|
| 2026-12-10, full day | 0 |
| 2026-12-11, to ~16:20 | **3 ERROR** (2 batch, 1 startup catch-up), from two processes |
| 2026-12-11, full day | **6 ERROR** |
| 2026-12-12, to ~16:36 | **0** |
| 2026-12-16, to ~16:29 | **1** (`Codebase watcher batch index failed`, same call site) |
| 2026-12-16, full day | **2** |
| 2026-12-17, to ~16:32 | **0** |
| 2026-12-18, to ~16:19 | **1** (`Codebase watcher batch index failed`, `database is locked`) |

## Root cause

Several backend processes index the same workspace concurrently, and SQLite allows only one writer. `SqliteCodebaseIndex.ReplaceChunksAsync` opens a transaction without a busy timeout or retry, so a contending writer surfaces immediately as `SQLite Error 5`. The watcher logs it at ERROR and the batch is dropped; the next drain/event usually re-indexes, but a startup catch-up that loses the race leaves the index stale until the next trigger. Whether a busy timeout is configured on this connection could not be confirmed from the log; no retry record accompanies these.

This is the same contention shape as the docs-index `database is locked` records of 2026-11-27 (`2026-11-25-docs-index-failures.md`), in a different index database.

## Impact

- Codebase search can serve a stale index after a lost write.
- These are the only ERROR records on 2026-12-11; severity is in recurrence, not volume.

## Resolution

1. Configure a busy timeout (for example 5 s) on the codebase index connection and retry `ReplaceChunksAsync` with backoff on `SQLITE_BUSY`.
2. Keep a per-workspace writer gate so only the dashboard owner writes the codebase index, as the docs watcher already does.
3. Log a lost batch at WARN with one summary per window instead of ERROR per batch.

No code was changed during this triage.

## Prevention

- A test that holds a write transaction on the index DB and asserts the next `ReplaceChunksAsync` waits and then succeeds.

## Related Issues

- `2026-11-25-docs-index-failures.md` — same `database is locked` contention in the docs index.
- `2026-11-28-skill-catalog-scan-disk-io.md` — a different SQLite failure (disk I/O) in the skill index.
