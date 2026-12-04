# Log triage summary

Rolling summary of ERROR/WARN triage of the active backend log (`backend.jsonl`) with the Eling log tools. Latest pass: **2026-12-03, active file up to about 16:40 UTC+7**: **2 ERROR / 433 WARN / 0 FATAL**. The full day of 2026-12-02 (archived file) closed at **0 ERROR / 669 WARN**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters.

**Identifier policy:** hosts, IPs, usernames, client workspace names, local filesystem paths and table/column names are redacted.

## Top 5 (2026-12-03)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | Dashboard owner lease: expired heartbeat, waiting, heartbeat failure | **326 WARN** (110 + 211 + 5) | [lease](2026-11-29-dashboard-lease-expired-heartbeat.md) (updated — new dead-owner variant) |
| 2 | `Docs watcher error in {Root}` | **52 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) (updated) |
| 3 | `/api/system/identity` 500 envelope | **14 WARN** | [identity](2026-11-18-system-identity-500-envelope.md) (updated) |
| 4 | MCP `request handler failed` | **9 WARN** | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) (updated) |
| 5 | `Apiker reimport failed for spec source` (HTTP 418) | **4 WARN** (3 on 12-01, 5 on 12-02) | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) (new) |

Below the top 5: `Docs rescan failed` 2, `Database unavailable; serving cached schema` 1, `Database registry watcher error` 1. **0** for `Codebase watcher buffer overflow`, `Audit flush failed`, `Peer promotion timeout`, `HTTP host crashed`, `Skill catalog scan failed`, `Failed to acquire the dashboard owner lease`.

## The two ERROR records on 2026-12-03

1. `Hosting failed to start` — `TaskCanceledException` in `KestrelServerImpl.BindAsync` at 05:21, development backend; normal start 7 seconds later. Recorded under the lease RCA as a startup-side twin of a stopped heartbeat.
2. `Codebase watcher failed to start on {Root}.` — `TaskCanceledException` from `SqliteCodebaseIndex.OpenAsync` at 05:31. `LogIndexStateAtStartupAsync` is documented as "never throws" but catches `Exception` except `OperationCanceledException`, so a cancellation escapes into the start-up ERROR path. Recorded under the lease RCA.

## What changed since the 2026-12-01 pass

- **Lease is still the dominant WARN family** and gained a new variant on 2026-12-03: an expired owner lease on the development port that no poll reclaims while the owning process is still alive and writing, with no heartbeat, no stop and no release record for that lease. The repetition mechanism (the WARN sits inside `IsRevocable`, so every peer poll logs it) is confirmed from the code.
- **Promotion timeout / host crash storm has stopped**: 0 on the full day of 2026-12-02 and 0 on 2026-12-03 so far; last record 2026-12-01 12:03.
- **Database cached-schema fallback dropped sharply**: 1,115 on 12-01 → 139 on 12-02 → 1 on 12-03 morning.
- **New family**: Apiker scheduled reimport failing with HTTP 418 from several workspaces on the same machine.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 42 ahead of `origin/main` and 0 behind, so no pull was needed. Nothing was staged or committed.
- No production code was changed.
