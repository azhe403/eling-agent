# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-15, active file up to about 16:29 UTC+7**: **0 ERROR / 117 WARN / 0 FATAL**. Full day 2026-12-14 (archived file): **0 ERROR / 171 WARN**. Full day 2026-12-13: **0 / 524**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. Apostrophes inside templates are JSON-escaped as `\u0027` in the file, so a literal filter containing `'` can miss records - filter on a prefix without the apostrophe instead. The active log is still being written; counts move between reads. Identifiers (hosts, IPs, ports, usernames, client workspace names, absolute paths) are redacted.

## Top 5 (2026-12-15, to ~16:29)

| # | Issue family | 12-15 | 12-14 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `{Tool} failed` (EditFile: stale oldString or locked file) | **31 WARN** | 7 (to ~16:28) | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 2 | `Docs watcher error in {Root}` | **23 WARN** | 33 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 3 | `Skipping skill folder` | **9 WARN** | 26 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 4 | `Tool '{ToolName}' rejected` (db_query) | **6 WARN** | 0 | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 5 | MCP `subscriptions/listen` request handler cancelled | **6 WARN** | 10 | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |

Also on 12-15: Apiker reimport 5. Long tail ~37. **0 on 12-15:** `Skill folder vanished`, `Could not enumerate`, `Unhandled exception`, `Database unavailable`, `Scan failed`, `Audit flush failed`, Elasticsearch tool ERRORs, `Peer promotion timeout`, `HTTP host crashed`, `Hosting failed to start`.

## Top 5 (2026-12-14, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `Docs watcher error in {Root}` | **33 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 2 | `Skipping skill folder` | **26 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 3 | `Apiker reimport failed for spec source` | **14 WARN** | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |
| 4 | MCP `subscriptions/listen` request handler cancelled | **10 WARN** | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |
| 5 | `{Tool} failed` (EditFile) | **7 WARN** | [tool failed](2026-12-13-tool-failed-file-contention.md) |

Also on 12-14: dashboard lease 6, `Skill folder vanished` 0, `Could not enumerate` 0. No ERROR and no FATAL.

## What changed since the 2026-12-14 pass

- **The volume keeps falling**: 3,115 (12-12) → 524 (12-13) → 171 (12-14) → 117 so far (12-15).
- **The skill-catalog and enumerate families are essentially gone**: `Skill folder vanished` is 0 on both 12-14 and 12-15, `Could not enumerate` is 0 on both. The `Skipping skill folder` record that remains is now the single hourly WARN the rate limiter allows (source line points at the new code).
- **EditFile is now the top family on 12-15** (31 `{Tool} failed` + 6 `Tool ... rejected`), all caller-side or file-contention failures from the shared checkout - no backend fault.
- **Docs watcher overflow is the steadiest family** (33 then 23) and the only one with a real missing-events risk that remains unfixed at the buffer-size level.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 80 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. Every family already had an RCA and was updated in place; no new RCA was needed.
- Counts on the 12-11 archive (1.3 GB) were not re-read this pass.
