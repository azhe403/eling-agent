# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-16, active file up to about 16:29 UTC+7**: **65 ERROR / 236 WARN / 0 FATAL**. Full day 2026-12-15 (archived file): **0 ERROR / 205 WARN**. Full day 2026-12-14: **0 / 171**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. Apostrophes in templates are JSON-escaped (`\u0027`), so a filter containing `'` can miss records - filter on a prefix without it. The active log is still being written; counts move between reads. Identifiers are redacted.

## Top 5 (2026-12-16, to ~16:29)

| # | Issue family | 12-16 | 12-15 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `HTTP host crashed on attempt #N` (DI cannot resolve the web-push store) | **64 ERROR** | 0 | [webpush DI](2026-12-16-webpush-di-unresolved-host-crash.md) (**new**) |
| 2 | `Skipping skill folder` | **34 WARN** | 30 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 3 | `Docs watcher error in {Root}` | **30 WARN** | 35 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 4 | `{Tool} failed` (EditFile / SearchFiles) | **16 WARN** | 61 | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 5 | `Apiker reimport failed` / MCP cancel (tie) | **9 / 9 WARN** | 8 / 6 | [Apiker](2026-12-01-apiker-reimport-http-418.md), [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |

Also on 12-16: `Docs rescan failed` 2, `Codebase watcher batch index failed` 1 ERROR (existing [codebase locked](2026-12-11-codebase-index-database-locked.md) RCA). Long tail ~136. **0 on 12-16:** `Database unavailable`, `Unhandled exception`, `Could not enumerate`, `Skill folder vanished`.

## Top 5 (2026-12-15, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `{Tool} failed` | **61 WARN** | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 2 | `Docs watcher error in {Root}` | **35 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 3 | `Skipping skill folder` | **30 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 4 | `Apiker reimport failed for spec source` | **8 WARN** | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 5 | MCP `subscriptions/listen` request handler cancelled | **6 WARN** | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |

Also on 12-15: `Docs rescan failed` 5 (SQLite locked on the docs index). No ERROR and no FATAL.

## What changed since the 2026-12-15 pass

- **A new, high-severity ERROR family appeared on 12-16**: the dashboard HTTP host cannot be built because `IWebPushSubscriptionStore` has no DI registration, and `HttpLoop` retries the deterministic failure with jitter (attempt 49 and counting) instead of failing fast. 64 of the day's 65 ERRORs are this one record.
- **12-15 was the quietest full day yet** (205 WARN, no ERROR). The two former giants stay at zero: `Could not enumerate` and `Skill folder vanished` are 0 on both 12-15 and 12-16.
- **Watcher and EditFile families remain the background noise** at a steady few dozen per day.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 35 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. One new RCA was created (web-push DI crash loop); the docs-watcher, skill-catalog, Apiker, MCP, tool-failed and codebase-index RCAs were updated in place.
