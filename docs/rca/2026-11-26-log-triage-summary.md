# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-17, active file up to about 16:32 UTC+7**: **0 ERROR / 62 WARN / 0 FATAL**. Full day 2026-12-16 (archived file): **130 ERROR / 539 WARN / 0 FATAL**. Full day 2026-12-15: **0 / 205**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. Apostrophes in templates are JSON-escaped (`\u0027`), so a filter containing `'` can miss records - filter on a prefix without it. The active log is still being written; counts move between reads. Identifiers are redacted.

## Top 5 (2026-12-17, to ~16:32)

| # | Issue family | 12-17 | 12-16 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `Skipping skill folder` | **22 WARN** | 70 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 2 | `{Tool} failed` (EditFile) | **15 WARN** | 38 | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 3 | MCP `subscriptions/listen` request handler cancelled | **6 WARN** | 19 | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |
| 4 | `Docs watcher error in {Root}` / `Apiker reimport failed` (tie) | **3 / 3 WARN** | 62 / 23 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md), [Apiker](2026-12-01-apiker-reimport-http-418.md) |

Long tail ~13. **0 on 12-17:** `HTTP host crashed`, `Shell job ... could not break away`, `Database unavailable`, `Unhandled exception`, `Could not enumerate`, `Skill folder vanished`, `Scan failed`.

## Top 5 (2026-12-16, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `HTTP host crashed on attempt #N` (DI cannot resolve the web-push store) | **128 ERROR** | [webpush DI](2026-12-16-webpush-di-unresolved-host-crash.md) |
| 2 | `Shell job ... could not break away from this host's job object` | **265 WARN** | [shell breakaway](2026-12-16-shell-job-breakaway-denied.md) (**new**) |
| 3 | `Skipping skill folder` | **70 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 4 | `Docs watcher error in {Root}` | **62 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 5 | `{Tool} failed` (EditFile) | **38 WARN** | [tool failed](2026-12-13-tool-failed-file-contention.md) |

Also on 12-16: Apiker 23, MCP cancel 19, `Codebase watcher ... database is locked` 2 ERROR. No `Database unavailable` and no `Unhandled exception`.

## What changed since the 2026-12-16 pass

- **12-17 is quiet again** (62 WARN, no ERROR): the web-push crash loop and the shell-breakaway records are both at zero.
- **12-16 was dominated by two new-ish families**: the web-push DI crash loop (128 ERROR) and detached shell jobs that cannot break away from the host job object (265 WARN). Both now have RCAs.
- **The former giants stay at zero**: `Could not enumerate` and `Skill folder vanished` are 0 on 12-16 and 12-17.
- **`Skipping skill folder` is the largest steady WARN family** across both days.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 19 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. Two new RCAs were created (shell breakaway, plus the web-push one from the previous pass updated to its full-day count); the docs-watcher, skill-catalog, Apiker, MCP, tool-failed and codebase-index RCAs were updated in place.
