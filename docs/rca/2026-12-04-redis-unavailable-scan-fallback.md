# RCA: Redis Unreachable — Scan Failures and Cached Fallback

**Period:** 2026-12-04 (first recorded) → 2026-12-10 (ongoing)
**Severity:** Medium–High — keyspace reads fail or serve stale cache; one shared Redis makes every dashboard instance degrade at once
**Status:** Open
**Scope:** Shared log; several workspaces on one machine against the same Redis connection. Identifiers reduced to a connection id.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses a connection id, method names and exception text only. The underlying Redis endpoint in the raw records is intentionally not reproduced.

---

## Summary

`Eling.Core.Database.RedisKeyReadService`, route `GET /api/databases/{id}/keys`, one Redis connection:

| Log day | `Scan failed` | `Redis unavailable; serving cached scan page` |
|---------|---------------|-----------------------------------------------|
| 2026-12-02, full day | 0 | 0 |
| 2026-12-03, full day | 0 | 0 |
| 2026-12-04 | 27 | 23 |
| 2026-12-05, morning | **500** | **379** |
| 2026-12-06 | **~1,182** | 0 |
| 2026-12-07, full day | **0** | 0 |
| 2026-12-08, full day | **0** | 0 |
| 2026-12-09, to ~16:20 | **0** | **~3** |
| 2026-12-09, full day | **0** | **6** |
| 2026-12-10, to ~16:20 | **0** | 0 |

The 12-09 full day confirms the deployment evidence: six cached-fallback WARNs with **zero** `Scan failed` WARNs, i.e. the inner record is DEBUG as `6b0eeb3` intended. Redis was intermittently unreachable; no scan failed outright.

**Deployment evidence (2026-12-09):** the fixed source is now running. `Scan failed` is absent from WARN while `Redis unavailable; serving cached scan page` appears a few times with the same `RedisConnectionException` / `ConnectTimeout` shape. That combination is exactly what `6b0eeb3` produces: the inner log at DEBUG and one WARN for the cached fallback. Redis is still intermittently unreachable; only the double-WARN and hard-failure behavior are gone.

On 12-07 and 12-08 neither template appears at WARN. Whether that is the Production backend now running `6b0eeb3` (where `Scan failed` is DEBUG), Redis being reachable again, or simply no one browsing the Redis key tree cannot be separated from WARN counts alone; the cached-fallback WARN is also 0, which argues for "no failing scans" rather than "failures hidden at DEBUG".

The signatures are new on 2026-12-04 and much worse on 2026-12-05. They are **not in the canonical database-connectivity RCA**: that covers MySQL/PostgreSQL schema cache; this is Redis key scanning.

## Two exception shapes

**A. `StackExchange.Redis.RedisConnectionException`.** "The message timed out in the backlog attempting to send because no connection became available (3000 ms)" / "not possible to connect" / `ConnectTimeout`, `command=SCAN`, `state: Connecting`, `last-heartbeat: never`. Thrown from `CursorEnumerable<RedisKey>.Enumerator.AwaitedNextAsync`. This is a **real connectivity failure** to the Redis server.

**B. `System.ObjectDisposedException: Cannot access a disposed object. Object name: 'Connection is being disposed'.`** Same call site, **121 occurrences on 2026-12-05 morning**. Once shape A has occurred, the connection-pool entry is disposed, and in-flight or retried enumerators then hit shape B on the *next* `MoveNextAsync`. This is a *consequence* of the connectivity failure, and it propagates differently (below).

## Mechanism (confirmed from code, `RedisKeyReadService.cs`)

1. `ScanAsync` → `ScanLiveAsync`.
2. `ScanLiveAsync` has its own `catch (Exception ex) { _logger.LogWarning(ex, "Scan failed"); throw; }` (`:248-252`), excluding only `OperationCanceledException`. **Every** failure is logged at WARN, *then* rethrown. This is why `Scan failed` counts roughly match or exceed `Redis unavailable`.
3. `ScanAsync` then catches `when (IsUnreachable(ex))` (`:184`), where `IsUnreachable` is **`(ex is RedisConnectionException or TimeoutException) && !IsCredentialFailure(ex)`** (`:68-70`). If a cached page exists it serves it with a second WARN (`Redis unavailable; serving cached scan page for {Id}`); otherwise it rethrows.
4. **`ObjectDisposedException` (shape B) is not `IsUnreachable`.** It is logged as `Scan failed`, rethrown, and **not** served from cache; the request fails (500 envelope). Only shape A gets the cached fallback.

So one physical failure can produce **two WARNs**, and retrying a failed scan against a disposed connection multiplies `Scan failed`.

## Root cause

Redis (a single shared instance) became unreachable or too slow, and `RedisKeyReadService` logs every attempt at WARN without rate limiting, plus a second WARN when it falls back to cache. Whether Redis itself is down or the client's connection pool is churning against it cannot be told from the logs alone; no Redis health record accompanies these. The spike on 2026-12-05 additionally suggests repeated retries from the dashboard against a connection that is already disposed.

**Fix applied (2026-12-05, test-first, `RedisKeyReadService` + `RedisKeyReadServiceOfflineTests`):** `ObjectDisposedException` is now treated as unreachable (`IsUnreachable`), so shape B also serves the cached page instead of failing the request; the inner `Scan failed` record moved from WARN to DEBUG, leaving **one WARN per request** (cached fallback, or API middleware 500). `Eling.Core.Tests` Redis subset 152/152, full 1204/1204. **Not done:** rate-limiting, backoff/circuit breaker, Redis health probing (below).

**Deployment note (2026-12-06):** the change is committed (`6b0eeb3`) but a separately running Production backend is **not** on this build; `Scan failed` is still `WARN` there, `Redis unavailable; serving cached scan page` stays 0, and shape B is not served from cache. The 2026-12-06 numbers are from that not-yet-rebuilt process; a process running this source would log `Scan failed` at DEBUG. The physical Redis outage is independent and unaffected.

## Impact

- `GET /api/databases/{id}/keys` degrades: stale cached pages when available, hard failure when not.
- On 2026-12-05 morning, WARN volume from this one family is ~880 records in a short window, crowding out everything else.
- Shared Redis means one server-side fault degrades all Eling instances on the machine simultaneously.

## Resolution

1. **Make `ObjectDisposedException` count as unreachable.** ~~Add it to `IsUnreachable` and do not re-log it inside `ScanLiveAsync` when it will be served from cache, so shape B also gets the cached fallback instead of failing.~~ **Applied (2026-12-05).**
2. **Log once per failure.** `ScanLiveAsync` logs `Scan failed` at WARN and rethrows; `ScanAsync` logs `Redis unavailable...`. ~~Keep the inner log at DEBUG or drop it; one WARN per request.~~ **Applied (2026-12-05): inner `Scan failed` is DEBUG.**
3. **Rate-limit.** First occurrence per connection per N seconds at WARN, repeats at DEBUG — as already recommended for the database cached-schema family.
4. **Stop hammering.** A short backoff/circuit breaker on `ScanAsync` per connection so a down Redis isn't retried on every keystroke/poll.
5. **Probe Redis health.** Log the connection-pool state transitions from `_pool`, so shape A vs B can be distinguished.

## Prevention

- Test: force `RedisConnectionException`, then dispose the connection mid-enumeration, assert cached fallback for both.
- Monitor Redis availability directly rather than inferring it from WARN volume.

## Related Issues

- `2026-11-18-database-connectivity-failures.md` — same "unavailable, serve cache" pattern, different adapter. `Redis unavailable; serving cached inspection` / `database list` / `during key delete` are siblings in this service, not yet counted.
