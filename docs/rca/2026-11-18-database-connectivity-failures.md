# RCA: Database Connectivity Failures — Cached Fallback & Schema Refresh

**Period:** 2026-11-18 → 2026-12-12 (recurring; near zero since 2026-12-10)
**Severity:** Medium–High — stale schema/query results served, schema endpoint failures
**Status:** Open — **1,115** cached-schema fallbacks on 2026-12-01 (full day), 139 on 2026-12-02, **1** on 2026-12-03 by the morning snapshot
**Scope:** This workspace and some client workspaces. Client identifiers are omitted; connection and correlation IDs retained.

**Identifier policy:** hosts, IPs, usernames and local paths are redacted; evidence uses connection, correlation and request IDs only.

---

## Summary

Database endpoints are unreachable or slow, producing several WARN signatures that share one root cause:

| Log day | `Schema failed for` | `serving cached ...` | `Query failed for` |
|---------|---------------------|----------------------|--------------------|
| 2026-11-18 | — | ~491 | — |
| 2026-11-23 | — | 370 | — |
| 2026-11-24 | — | 674 | — |
| 2026-11-25 | — | 182 | — |
| 2026-11-26 | 844 | 179 | — |
| 2026-11-27 | **1,056** | **33** | **9** |
| 2026-12-01, 08:47 | 0 | **898** | 0 |
| 2026-12-01, full day | **1,115** | **1,115** | (not recounted) |
| 2026-12-02, active file | 0 | **139** | 0 |
| 2026-12-03, active file | 0 | **1** | 0 |
| 2026-12-04, full day | 0 | **26** | 0 |
| 2026-12-05, active file | 0 | **~385** | 0 |
| 2026-12-06 | 0 | **~904** | 0 |
| 2026-12-07, full day | 0 | **0** | 0 |
| 2026-12-08, to ~14:00 | 0 | **0** | 0 |
| 2026-12-08, full day | 0 | **161** | 0 |
| 2026-12-09, to ~16:20 | 0 | **639** | 0 |
| 2026-12-09, full day | **492** | **1,278** | 0 |
| 2026-12-10, full day | 1 | 2 | 0 |
| 2026-12-11, to ~16:20 | 3 | 0 | 0 |

The 12-09 flood did not persist: 12-10 has 3 records total and 12-11 has 3 (all `Schema failed` from cancelled reads). The one WARN each on 12-10/12-11 is the failure of a single schema read, not a connectivity outage.
| 2026-12-10, to ~16:20 | 1 | 1 | 0 |

**New on 12-09:** `Schema failed for {Id}` (**246**) is the same `DatabaseUnavailableException` / MySQL `Connect Timeout expired` from `MySqlDatabaseAdapter.GetSchemaAsync`, but thrown from the `/api/databases/{id}/schema` endpoint instead of the cached fallback path. One `Mutate failed for {Id}` on the `/mutate` endpoint shares the same cause. The family total on 12-09 is therefore ~886 WARN at ~16:20, the largest group by far. The 12-08 revival starts in the evening (the 23:34 record is the last of 161 for that day).

At the 2026-11-27 17:06 snapshot the database family was the single largest WARN group in the active log. On 2026-12-01 it is again the dominant WARN, with 898 cached-schema fallbacks in the active file and no `Schema failed for` or `Query failed for` records. The sampled records are `DatabaseUnavailableException` from `MySqlDatabaseAdapter.GetSchemaAsync`; the affected connection IDs are opaque and omitted here.

**2026-12-01, 17:19 re-read:** the count on the active log was 900 at that snapshot. **2026-12-02 correction:** the full-day total for `Database unavailable; serving cached schema` is **1,115** in the archived `backend-2026-12-01` file. The earlier snapshot numbers were inflated by concatenated log lines; the literal `"MessageTemplate"` filter counts per line. On 2026-12-02 (active file) the count was 139. A correction to the earlier note: the inner exception is not always `MySqlException: Connect Timeout expired`. The latest record wraps `OperationCanceledException` thrown from `MySqlConnection.OpenAsync`. The share of each variant was not counted.

**New related signature:** `Failed to write cached schema for {Id} to {Path}.` appeared 4 times, with `TimeoutException: Timed out after 00:00:05 waiting for the cache lock` from `CacheFileLock.Run` in `JsonDatabaseReadCache.SetSchema`. This is contention on the shared schema cache file, not connectivity. When it happens the fresh schema is not cached, so a later outage would serve older data. Which process held the lock was not determined.

## Failure paths

**1. Schema refresh failure.** `DatabaseReadService.RefreshDatabaseListAsync` → `MySqlDatabaseAdapter.ListDatabasesAsync` throws before fallback, so `/api/databases/{id}/schema` fails. New on 2026-11-27: `System.OperationCanceledException` from `MySqlConnector.Core.CommandExecutor.ExecuteReaderAsync` during schema read, alongside `Unable to connect to any of the specified MySQL hosts`.

**2. Cached fallback.** `GetSchemaAsync` / `QueryAsync` catch `DatabaseUnavailableException` and serve cached data when `preferCache` is true. Requests succeed with stale results and one warning per call. Connections: `01m7pa413rv4e62ax4n5v83ww6` (PostgreSQL), `01m56nbbdjg2366h1755kjhh6j`, `01m83pb0xyd12s0g60c54qfan8` (MySQL).

**3. Query syntax failure (new, 9 records).** A generated query failed with `You have an error in your SQL syntax ... near '<table> where <column> = 'OPEN' LIMIT 250'`. Table and column names are replaced with dummies. This is an agent-produced SQL bug, not connectivity, but it lands in the same subsystem and log window.

## Evidence

- Counts from `backend.jsonl` via literal `contains` (`filteredTotal`): `"Schema failed for"` → 1,056; `"Database unavailable; serving cached"` → 33; `"Query failed for"` → 9 at 17:08 UTC+7.
- Additional connection IDs seen: `01m5h8akx1xfdzrqt5ga13ra2w`, `01m6fpmfjwkccb2qeyagmtzxnq`. Request paths are `/api/databases/{id}/schema` and `/api/databases/{id}/query`.
- Correlation IDs: `http-6a9edb4d`, `http-8d9368ac`, `http-387ec1ad`, `http-50a92135`.
- Earlier failure variants: `Connect Timeout expired`, `Command Timeout expired`, `SocketException (995)`, DNS `SocketException (11004)`, `(10065)`, `(10053)`.
- A separate cause on 2026-11-20 was unimported connections: `appsettings.json` entries are not auto-registered.

## Impact

- The schema endpoint fails outright on the refresh path; the fallback path serves stale data.
- Combined volume exceeded 1,000 warnings on 2026-11-27, crowding out other signals.

## Fix applied (2026-12-09, test-first)

A shared `DatabaseUnavailableLogThrottle` in `Eling.Core.Database` now emits **one WARN per connection per message template per hour**; every other failure in that window is DEBUG. `DatabaseReadService` uses it for cached query/schema/list fallbacks, and `DatabaseEndpoints` uses it for `Schema failed for {Id}`. The message templates are unchanged, so the cached-fallback and hard-endpoint variants remain distinguishable in telemetry — they just share one rate-limit policy. `TimeProvider` is injectable so the window is testable without sleeping.

Verification: the throttle tests were red before the implementation (3 WARNs instead of 1), and the service tests were red before the service change. The throttle test also caught a real defect in the first implementation — keying only by connection made the cached-fallback and endpoint variants suppress each other; the key now includes the template. A full backend run additionally caught a repo field-naming convention violation (`_unavailableLog` had to be renamed `_databaseUnavailableLog`). New throttle tests 3/3, `DatabaseReadServiceCacheTests` 9/9, full `Eling.Core.Tests` **1287/1287**, targeted backend tests **28/28** (database + field-naming convention). The full backend suite (`Eling.Backend.Tests`, excluding the real-process `DashboardLifecycleTests`) finished **1656/1656** after the field rename; an earlier run with the old field name failed the naming convention and was stopped and restarted. An unrelated `RuntimeDirWatcherTests.FileRenamed_NotifiesRuntimes` timing failure appeared in the discarded run only.

Not done: backoff/circuit breaker against a dead endpoint, and surfacing the outage as a dashboard health signal instead of inferring it from WARN volume.

## Resolution

1. Restore reachability to the endpoints behind the connection IDs above. Latest variants include command cancellation as well as connect failures, so check both network and command timeouts. Use a read-only query and confirm `fromCache = false`.
2. Import connections explicitly with `db_import_connections`; refer to them by ID, not host.
3. Apply cached fallback to the `RefreshDatabaseListAsync` path and mark cached responses as stale in the API result.
4. Rate-limit the fallback warning: first occurrence per connection per hour at WARN, subsequent ones at DEBUG.
5. For query syntax failures, fix the SQL generator's handling of `LIMIT` and string literals rather than treating it as an infrastructure issue.

## Prevention

- Startup connectivity and DNS health checks for registered connections.
- CI/CD reachability validation for database endpoints.
- Monitor db failure rate directly rather than relying on log volume.

## Related Issues

- Promotion port storm — concurrent incident dominating the same shared log.
- Earlier unimported-connection failure (2026-11-20) — separate prerequisite, not a connectivity failure.
