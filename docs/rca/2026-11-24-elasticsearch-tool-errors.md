# RCA: Elasticsearch MCP Tools Return Unhandled Tool Errors

**Period:** 2026-11-24 (first investigated) → 2026-12-08 (recurring)
**Severity:** Low–Medium — a tool call fails, no backend request or service is down
**Status:** Open; the 403 cause is known (missing index privilege on the ES side); the 400 is not fully diagnosed
**Scope:** Read-only Elasticsearch tools on one configured connection. Identifiers reduced to a connection id and tool names.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses tool names, HTTP status codes, exception text and correlation ids only.

---

## Summary

```
Tool '{ToolName}' threw an unhandled exception.
System.InvalidOperationException: elasticsearch rejected the request (400): all shards failed
   at Eling.Backend.Mcp.Tools.EsSearchTool.SearchAsync(...)
```

```
Tool '{ToolName}' threw an unhandled exception.
System.InvalidOperationException: authentication failed (403): the authenticated account lacks permission for this request
   at Eling.Backend.Mcp.Tools.EsMappingTool.MappingAsync(...)
```

`SourceContext = Eling.Backend.Mcp.Filters.ToolExceptionFilter`, `Level = Error`.

| Log day | Count |
|---------|-------|
| 2026-12-07, full day | 0 |
| 2026-12-08, to ~16:30 | **2** (`es_search` 400, `es_mapping` 403, two correlation ids, one Production process) |

## Mechanism (from code)

1. `EsSearchTool` / `EsMappingTool` call the read-only Elasticsearch client, which throws a typed `ElasticsearchApiException` / `ElasticsearchUnavailableException` / `ElasticsearchUnauthenticatedException`.
2. Each tool converts it into a plain `InvalidOperationException`: for an API rejection, `"elasticsearch rejected the request ({Status}): {Reason}"`; for an authentication failure, `CallerSafeDetail`.
3. `ToolExceptionFilter` logs the remaining exception at ERROR with template `Tool '{ToolName}' threw an unhandled exception.` The MCP client receives a tool error, not a crashed backend.

So the ERROR level reflects the tool boundary, not a failed request or a host crash. The two records on 12-08 are two distinct ES responses from the same connection, about a minute apart.

## Root cause

- **403 (`es_mapping`) — known.** The configured read-only account lacks the `monitor` privilege on the requested index. This was verified on 2026-11-24 by reproducing the request: `indices:monitor/stats` was unauthorized, while cat-indices listing and `_count` still worked, so the connection itself was healthy. `ElasticsearchReadService.GetIndexDetailAsync` always composes mapping → settings → stats, so the whole detail call fails at stats; the MCP `es_mapping` tool uses the same method. Eling now preserves the real ES status in the typed exception and exposes a caller-safe detail. **The fix is on the Elasticsearch side: grant `monitor` on the affected index.** Redacting credentials does not help — it is a privilege problem, not bad credentials.
- **400 `all shards failed` (`es_search`) — not fully diagnosed.** This is a refusal from the ES cluster's search layer (the same text can come from a permissions problem on one shard, an invalid query, or an index whose shards are unavailable). The log does not carry the index name, query or shard detail, so no single cause can be proven. It occurred in the same workspace and minute window as the 403, so a related permissions restriction is plausible but not established.

## Impact

- The two MCP tool calls return errors to the caller. No request fails, no lease or host is affected, and the connection remains usable for other operations.
- ERROR-level records are rare in this log (2 on 12-08 against ~293 WARN), so they stand out in triage; this family is small but should not be read as a backend outage.

## Resolution

1. Grant the `monitor` index privilege to the configured ES account; re-run `es_mapping` to confirm.
2. Preserve more context in the tool error for `all shards failed`: index, query summary and the shard failure reason, with host and credentials redacted, so the 400 can be attributed.
3. Consider logging a *tool* failure at WARN (the MCP client already receives the error) and reserving ERROR for backend faults.

No code was changed during this triage.

## Prevention

- A test that feeds each typed ES exception through a tool and asserts the caller sees the caller-safe detail and that no credentials/host leak into the log.

## Related Issues

- The earlier 403 investigation is recorded in project memory (`elasticsearch`, `es-index`, `monitor-privilege`, 2026-11-24); this is its first RCA.
- The 2026-12-08 Redis and database cached-schema families are unrelated despite also involving a datastore.
