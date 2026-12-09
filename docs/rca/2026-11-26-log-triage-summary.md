# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-09, active file up to about 16:20 UTC+7**: **0 ERROR / ~1,000 WARN / 0 FATAL**. Full day 2026-12-08 (archived file): **2 ERROR / 525 WARN / 0 FATAL**. Full day 2026-12-07: **0 / 458**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. The active log is still being written: `Docs watcher error` went from 19 to ~19 again after a burst, and per-template readings must be taken close together. On 12-09 the listed families account for ~942 of ~1,000 WARN; the remainder is a long tail of small templates.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names, local filesystem paths and table/column names are redacted.

## Top 5 (2026-12-09, to ~16:20)

| # | Issue family | 12-09 | 12-08 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | MySQL unavailable (`Database unavailable; serving cached schema` 639 + `Schema failed for` 246 + `Mutate failed` 1) | **~886 WARN** | 161 | [database](2026-11-18-database-connectivity-failures.md) |
| 2 | `Unhandled exception ... 500 envelope` (git identity read cancelled) | **19 WARN** | 0 | [identity](2026-11-18-system-identity-500-envelope.md) |
| 3 | `Docs watcher error in {Root}` | **19 WARN** | 8 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 4 | `Apiker reimport failed for spec source` | **11 WARN** | 11 | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 5 | Semantic judge HTTP 530 | **10 WARN** | 20 | [judge 530](2026-11-17-semantic-judge-provider-530.md) |

Below the top 5: `Codebase watcher buffer overflow` 8 (same buffer-overflow class as the docs watcher), MCP `subscriptions/listen` cancel 6, `file_read failed for '{Path}'` 3 (missing hook/source files, benign), `Audit flush failed` 1 (`SQLite Error 5: database is locked`), `Redis unavailable; serving cached scan page` ~3.

**0 on 12-09:** all four dashboard-lease WARN families, `Scan failed` (Redis), Elasticsearch tool ERRORs, `Peer promotion timeout`, `HTTP host crashed`, `Hosting failed to start`. **2 ERROR on 12-08** were Elasticsearch MCP tools (`es_search` 400, `es_mapping` 403) — see [elasticsearch tool errors](2026-11-24-elasticsearch-tool-errors.md). No new RCA was needed on 12-09: all five families already had one and were updated in place.

## What changed since 2026-12-08

- **MySQL came back with a vengeance.** The cached-schema family went 161 (12-08 full day) → 639 on 12-09, and a sibling `Schema failed for {Id}` with the same `DatabaseUnavailableException` / `Connect Timeout expired` appeared 246 times on `/api/databases/{id}/schema`, plus one `/mutate` failure. This makes MySQL ~886 WARN, ~89% of the day's total. It is the only family that grew substantially.
- **The two logging fixes are now visible in Production.** `Scan failed` is 0 while `Redis unavailable; serving cached scan page` is ~3 — the exact shape of `6b0eeb3`. All lease WARN families are 0, consistent with the 12-08 `HttpLoop` change being deployed. Redis is still intermittently unreachable; what disappeared is the double WARN and hard failure, not the outage.
- **Elasticsearch tool ERRORs did not recur.** Judge 530 halved (20 → 10) and is clustered at 15:47–15:49. `Unhandled exception` returned (0 → 19) with the familiar cancelled-git-read shape.
- **Watcher noise persists:** docs watcher 8 → 19, plus 8 codebase-watcher overflows on the same workspace root.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 2 ahead of `origin/main` and 0 behind, so no pull was needed. Other sessions pushed and committed since the previous pass. Nothing staged or committed by this triage.
- No production code was changed by this triage. The 12-08 lease fix and two foreign staged Redis test files remain in the shared checkout; this triage did not touch the index.
