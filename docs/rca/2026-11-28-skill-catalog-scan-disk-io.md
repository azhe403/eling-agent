# RCA: Skill Catalog Scan Failed With SQLite Disk I/O Error

**Date:** 2026-11-28 (first seen 09:00:12 UTC+7) → 2026-12-12 (recurring)
**Severity:** Medium — skill catalog stale after failed startup scan
**Status:** Open; two observed occurrences on separate log days
**Scope:** This workspace (Production). No client-workspace identifiers recorded.

**Identifier policy:** local filesystem paths and hostnames are redacted; evidence uses process IDs, method names and exception text only.

---

## Summary

At startup the backend logged:

```
Skill catalog scan failed on startup; continuing with the existing index.
Microsoft.Data.Sqlite.SqliteException (0x80004005): SQLite Error 10: 'disk I/O error'
   at Microsoft.Data.Sqlite.SqliteException.ThrowExceptionForRC(...)
```

`ProcessId = 15676`, `CorrelationId = -`, `AspNetEnvironment = Production`. The service continues with the existing index, so skills can still be listed but the catalog is not refreshed.

## Evidence

- `backend.jsonl`, literal `contains = "Skill catalog scan failed"` → `filteredTotal = 1` at 09:38 UTC+7 on 2026-11-28 and `1` at 08:56 UTC+7 on 2026-12-01 (a different process ID). Both records name `SqliteSkillIndex.UpsertAsync` → `SkillCatalogScanner.ScanAsync` → `SkillCatalogScanHostedService.ScanSafeAsync`.
- Exception is `SQLite Error 10`, a low-level I/O failure during index open/read, not a schema or foreign-key error.
- The active backend log for 2026-11-27 reached about 1 GB, so disk pressure is plausible but was not verified in this triage.

## Root cause

The SQLite file backing the skill catalog could not be read at scan time. `SQLite Error 10` indicates the OS rejected an I/O operation on the database file. Possible causes include insufficient disk space, a transient storage error, or a locked/removable volume. The startup path treats the failure as non-fatal and keeps the old index, which is the right degradation but leaves the catalog stale.

## Impact

- Newly added or changed skills are invisible until a later successful scan.
- One WARN per affected startup; no user-facing outage.

## Resolution

1. Check free disk space and file integrity on the machine-global agent data directory.
2. Add bounded retry with backoff around the skill catalog index open/read at startup.
3. Log the failing path at DEBUG with a relative path and keep the WARN message generic.
4. Alert when the catalog scan fails on consecutive startups.

## Prevention

- Monitor disk free space for the agent data directory.
- Add a startup health signal for the skill catalog index so staleness is visible in the dashboard.

## Related Issues

- Docs index `SQLite Error 5: 'database is locked'` (2026-11-27) — a different SQLite failure in a different subsystem, but both point to shared storage pressure and concurrency.

## Update 2026-12-11: rows removed for vanished folders

A second scanner signature dominates 2026-12-11:

```
Skill '{Name}' folder vanished; removing its row from the active index.
   at Eling.Core.Skill.Scanning.SkillCatalogScanner
```

| Log day | `folder vanished` | `Skipping skill folder ... SKILL.md is missing` |
|---------|-------------------|--------------------------------------------------|
| 2026-12-10, full day | 0 | — |
| 2026-12-11, to ~16:20 | **640** | 7 |
| 2026-12-11, full day | **1,464** | (not recounted) |
| 2026-12-12, to ~16:36 | **528** | (not recounted) |
| 2026-12-12, full day | **1,961** | (not recounted) |
| 2026-12-13, full day | **64** | 152 |
| 2026-12-14, to ~16:28 | **0** | 6 |
| 2026-12-14, full day | **0** | 26 |
| 2026-12-15, to ~16:29 | **0** | 9 |
| 2026-12-15, full day | **0** | 30 |
| 2026-12-16, to ~16:29 | **0** | 34 |
| 2026-12-16, full day | **0** | 70 |
| 2026-12-17, to ~16:32 | **0** | 22 |
| 2026-12-17, full day | **0** | 37 |
| 2026-12-18, to ~16:19 | **0** | 8 |

All 640 records on 12-11 come from three Production/Development processes in the same workspace, then stop. The likely shape is a catalog rescan racing a skill-store sync that renames or replaces folders, so rows are removed for folders that are being rewritten underneath the scan. The sample name is reduced to a skill name only. Whether the rows are re-added by a later scan was not verified in this triage; if they are, the user-visible effect is catalog churn rather than permanent loss. No code was changed.

## Fix applied (2026-12-14, code first then tests)

1. **The two dominant WARNs are rate-limited.** `Skipping skill folder ... SKILL.md is missing` and `Skill '{Name}' folder vanished ...` go through `RepeatLogLimiter` (one per folder or name per hour; repeats keep the same template at DEBUG).
2. **A vanished row waits out a grace before removal.** The scanner is a singleton, so it keeps a per-name first-missing timestamp: a row is removed only after its path stayed missing for 60 s. A folder that reappears inside the grace (a sync finishing a rename) keeps its row and avoids the delete-and-re-add churn. The `TimeProvider` is injectable for tests.

Tests (written after the code, per the workspace rule): `MissingSkillFile_WarnsOncePerWindow`, `VanishedSkillRow_IsKeptUntilTheGraceThenRemoved`, `VanishedSkillRow_ThatReappears_IsNotRemoved`. The existing `Scan_marks_missing_folders` test encoded immediate removal, so it was updated to the new contract (kept inside the grace, removed after it). `SkillCatalogScannerTests` 18/18; `Eling.Core.Tests` 1440/1440.
