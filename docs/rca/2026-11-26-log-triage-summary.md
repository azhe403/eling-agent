# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-14, active file up to about 16:28 UTC+7**: **0 ERROR / 76 WARN / 0 FATAL**. Full day 2026-12-13 (archived file): **0 ERROR / 524 WARN**. Full day 2026-12-12: **0 / 3,115**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. The active log is still being written; counts move between reads. Identifiers (hosts, IPs, ports, usernames, client workspace names, absolute paths) are redacted; evidence uses ids and relative paths only.

## Top 5 (2026-12-14, to ~16:28)

| # | Issue family | 12-14 | 12-13 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `Docs watcher error in {Root}` | **19 WARN** | 14 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 2 | `Apiker reimport failed for spec source` | **8 WARN** | 92 | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 3 | `{Tool} failed` (EditFile) | **7 WARN** | 54 | [tool failed](2026-12-13-tool-failed-file-contention.md) (**new**) |
| 4 | MCP `subscriptions/listen` request handler cancelled | **6 WARN** | 48 | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |
| 5 | `Skipping skill folder` / dashboard lease (tie) | **6 / 6 WARN** | 152 / 18 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md), [lease](2026-11-29-dashboard-lease-expired-heartbeat.md) |

Below the top 5: `Codebase watcher buffer overflow` 2, and a long tail (~28) of single records. **0 on 12-14:** `Could not enumerate`, `Skill folder vanished`, `Unhandled exception`, `Database unavailable`, `Scan failed`, `Audit flush failed`, Elasticsearch tool ERRORs, `Peer promotion timeout`, `HTTP host crashed`, `Hosting failed to start`.

## Top 5 (2026-12-13, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `Skipping skill folder {Folder}: SKILL.md is missing` | **152 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 2 | `Apiker reimport failed for spec source` | **92 WARN** | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 3 | `Skill '{Name}' folder vanished` | **64 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 4 | `{Tool} failed` (EditFile) | **54 WARN** | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 5 | MCP `subscriptions/listen` request handler cancelled | **48 WARN** | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |

Also on 12-13: dashboard lease 18, docs watcher 14, codebase watcher 6. No ERROR and no FATAL.

## What changed since the 2026-12-13 pass

- **No ERROR on either day**, and the two former giants stayed gone: `Could not enumerate` is **0** on 12-13 and 12-14, and MySQL / unhandled 500s are 0.
- **Skill catalog churn is now the biggest single family**: `Skipping skill folder` (152) plus `folder vanished` (64) on 12-13. Both point at the same scanner over the same external skill folders.
- **Apiker still leads after the backoff fix**: 92 on 12-13, 8 on 12-14. The 12-14 stack traces show the new `RepeatLogLimiter` parameter, so the build is live; the remaining records are distributed across sources and hours.
- **A new small family got its own RCA**: `{Tool} failed` for `EditFile`, split between stale `oldString` (caller error) and a locked file (no write retry).
- Total WARN volume is down sharply from 12-12's 3,115 to 524 on 12-13 and 76 so far on 12-14.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 25 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. One new RCA was created (tool failed); the skill-catalog, Apiker, MCP, docs-watcher and lease RCAs were updated in place.
