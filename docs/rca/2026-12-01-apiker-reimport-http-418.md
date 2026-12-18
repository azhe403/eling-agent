# RCA: Apiker Scheduled Reimport Fails With HTTP 418

**Period:** 2026-12-01 (first recorded) → 2026-12-16 (recurring)
**Severity:** Medium — the scheduled reimport never succeeds, so imported modules are never refreshed
**Status:** Open
**Scope:** Every backend process on this machine that loads the Apiker scheduler, across several workspaces. Identifiers are reduced to a spec-source id.

**Identifier policy:** hosts, IPs, usernames, client workspace names and local paths are redacted. Evidence uses the spec-source id, process IDs and HTTP status only.

---

## Summary

```
Apiker reimport failed for spec source {SpecSourceId}
System.InvalidOperationException: fetch failed with HTTP 418
   at Eling.Backend.Apiker.ApikerImportService.FetchAsync(...)
   at Eling.Backend.Apiker.ApikerImportService.RefreshAsync(...)
```

`SourceContext = Eling.Backend.Apiker.ApikerImportScheduler`, one fixed spec source (`spec-3ca1034e5758`).

| Log day | Count |
|---------|-------|
| 2026-11-26 → 2026-11-30 | 0 |
| 2026-12-01 | 3 (21:04, 23:05) |
| 2026-12-02 | 5 (07:34, 22:07, 23:08 among them) |
| 2026-12-03, morning | 4 (06:22, 07:22, …) |
| 2026-12-06 | ~40 |
| 2026-12-07, full day | 24 |
| 2026-12-08, full day so far | 11 (2 × HTTP 418, the rest a new shape, below) |
| 2026-12-09, to ~16:20 | **11** (all `HttpRequestException` / `SocketException (10061)` connection refused against the same loopback spec source `spec-aeab90706f8e`; no 418 on this day) |
| 2026-12-09, full day | **28** |
| 2026-12-10, full day | **34** (a second spec source now answers HTTP 404; the loopback source is still refused) |
| 2026-12-11, to ~16:20 | **20** (connection refused + HTTP 404, both spec sources) |
| 2026-12-11, full day | **49** |
| 2026-12-12, to ~16:36 | **31** (a new shape: a remote spec host times out on connect, `SocketException (10060)`, instead of refusing) |
| 2026-12-12, full day | **53** |
| 2026-12-13, to ~17:28 | **35** (all the connect-timeout shape) |
| 2026-12-13, full day | **92** |
| 2026-12-14, to ~16:28 | **8** (the backoff and rate limit from commit 037de4d are visible in this build's stack traces; the remaining records are spread across sources and hours) |
| 2026-12-14, full day | **14** |
| 2026-12-15, to ~16:29 | **5** (one is a loopback URL pointing at the dashboard port, which was not listening) |
| 2026-12-15, full day | **8** |
| 2026-12-16, to ~16:29 | **9** (a loopback URL for a local spec server, plus the remote connect-timeout shapes) |
| 2026-12-16, full day | **23** |
| 2026-12-17, to ~16:32 | **3** |
| 2026-12-17, full day | **3** |
| 2026-12-18, to ~16:19 | **6** |

### 2026-12-07 / 12-08 update

- The 418 now also comes from a **second spec source** (`spec-b500ff2e699b`) and from a manual `POST /api/apiker/spec-sources/{id}/refresh`, not only from the scheduler. So the refusal is not specific to `spec-3ca1034e5758`.
- **New shape on 2026-12-08:** `HttpRequestException` / `SocketException (10061)` "actively refused" against a **loopback** URL for spec source `spec-aeab90706f8e`, from the Development backend. That is a local spec server that is not running, not a remote refusal. It shares the template and the missing backoff, but its fix is configuration (start the local server or disable that schedule), not the 418 investigation.

## Root cause

HTTP **418** is not a standard status for an API error; servers commonly return it as a bot or hotlink filter, or as a custom "I refuse" response. The scheduler fetches the OpenAPI document over HTTP on a schedule, and the fetch is refused before any parsing happens, so the failure is at the transport/authorization boundary, not in the importer's parsing. Which component returns 418 (upstream API, CDN, WAF, or the proxy in front of it) is **not proven** from the logs: the exception carries the status only, and the URL is not logged.

Notable: the same spec-source id fails from **several different workspaces and processes on the same machine**, minutes apart. That points to a property of the source (the URL or the host refusing this client, rate limiting, or an auth header that is missing or stale) rather than to one broken workspace.

## Impact

- Scheduled refresh never lands; the module keeps serving whatever was imported manually.
- One WARN per attempt per workspace, so the record count grows with the number of backends, not with the number of distinct problems.

## Resolution

1. Log the failing status **and** the redacted origin (scheme + host) plus the response body's first line, so the refusing party is identifiable.
2. Treat 4xx as a configuration problem: surface it in the Apiker UI as a spec-source health state, and back off exponentially instead of retrying on the normal cadence.
3. Verify whether the source expects an auth header or a user agent, and whether the schedule should be disabled while it fails.
4. Deduplicate across processes: the scheduler should not run the same spec source in every backend on the machine.

No code was changed during this triage.

## Prevention

- A test that feeds the importer a 418 response and asserts a typed, surfaced error with backoff.

## Related Issues

- None known. The other 2026-12-01..03 signatures are unrelated.
