# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-12, active file up to about 16:36 UTC+7**: **0 ERROR / 1,535 WARN / 0 FATAL**. Full day 2026-12-11 (archived file, 1.3 GB): **6 ERROR / 5,179 WARN**. Full day 2026-12-10: **0 / 2,246**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. The active log is still being written; counts move between reads. Identifiers (hosts, IPs, ports, usernames, client workspace names, absolute paths) are redacted; evidence uses ids and relative paths only.

## Top 5 (2026-12-12, to ~16:36)

| # | Issue family | 12-12 | 12-11 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `Could not enumerate {Dir} while looking for ignore files` | **883 WARN** | 3,364 | [gitignore enumerate](2026-12-10-gitignore-enumerate-failure.md) |
| 2 | `Skill '{Name}' folder vanished` | **528 WARN** | 1,464 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 3 | `Apiker reimport failed for spec source` | **31 WARN** | 49 | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 4 | MCP `subscriptions/listen` request handler cancelled | **10 WARN** | (not recounted) | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |
| 5 | `Docs watcher error in {Root}` | **6 WARN** | 11 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |

Below the top 5 on 12-12: `Codebase watcher buffer overflow` 3, judge provider failure 1, and a small long tail (~73).

**0 on 12-12:** `Database unavailable`, `Schema failed`, `Unhandled exception`, dashboard-lease families, `Scan failed`, `Audit flush failed`, `Peer promotion timeout`, `HTTP host crashed`, `Hosting failed to start`, Elasticsearch tool ERRORs.

## Top 5 (2026-12-11, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `Could not enumerate {Dir} while looking for ignore files` | **3,364 WARN** | [gitignore enumerate](2026-12-10-gitignore-enumerate-failure.md) |
| 2 | `Skill '{Name}' folder vanished` | **1,464 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 3 | `Apiker reimport failed for spec source` | **49 WARN** | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 4 | `Codebase watcher buffer overflow` | **18 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 5 | Semantic judge provider failure | **18 WARN** | [judge 530](2026-11-17-semantic-judge-provider-530.md) |

The **6 ERROR** records on 12-11 are the codebase-index lock family (`SQLite Error 5: 'database is locked'` in `SqliteCodebaseIndex.ReplaceChunksAsync`) - see [codebase index locked](2026-12-11-codebase-index-database-locked.md).

## What changed since the 2026-12-11 pass

- **Two families own the volume**: enumerate (~64% of 12-12 WARN, ~65% of 12-11) and skill-folder-vanished (~34% and ~28%). Everything else is a long tail.
- The enumerate fix (skip `.bin*`, DEBUG on failure) exists in the working tree but is **not committed or deployed**, so running binaries still log it; the 883 records on 12-12 come from the old behavior.
- **Apiker has a new failure shape**: besides the loopback refusal and HTTP 404, a remote spec host now times out on connect (`SocketException (10060)`). Same missing backoff.
- **MySQL and `Unhandled exception` stayed near zero** across 12-11 and 12-12.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 55 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. All five top families already had an RCA and were updated in place; no new RCA was needed.
- The 12-11 archive is 1.3 GB, so each dated read is slower; counts there were taken in one pass and not recounted.
