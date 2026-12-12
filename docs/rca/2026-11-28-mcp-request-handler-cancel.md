# RCA: MCP subscriptions/listen Handler Cancelled After Long Wait

**Date:** 2026-11-28 → 2026-12-12 (ongoing)
**Severity:** Low — noisy framework WARN, no confirmed user-facing failure
**Status:** Open; recurring on each log day
**Scope:** This workspace (Production). No client-workspace identifiers recorded.

**Identifier policy:** client/workspace identifiers and local paths are redacted; evidence uses process IDs, method names and elapsed time only.

---

## Summary

The MCP server logged:

```
{EndpointName} method '{Method}' request handler failed in {ElapsedMilliseconds}ms.
System.OperationCanceledException: The operation was canceled.
   at ModelContextProtocol.McpSessionHandler.SendMessageAsync(...)
   at ModelContextProtocol.McpSessionHandler.HandleRequestAsync(...)
   at ModelContextProtocol.McpSessionHandler.HandleMessageCoreAsync(...)
```

`Method = subscriptions/listen`, `ElapsedMilliseconds = 3644338.9` (about 60.7 minutes), `ProcessId = 6824`, `AspNetEnvironment = Production`, `EventId = LogRequestHandlerException`.

## Evidence

- `backend.jsonl`, literal `contains = "request handler failed"` → `filteredTotal = 1` on 2026-11-28, `5` on 2026-11-29, `3` at 09:07 UTC+7 and `14` at 17:04 UTC+7 on 2026-11-30, `8` at 08:33 UTC+7 on 2026-12-01.
- Full-day re-reads with a literal template filter: **15 on 2026-12-01** (archived file); **10 on 2026-12-02 so far**; **9 on 2026-12-03**; **19 on 2026-12-04**; **~11 on 2026-12-05 so far** (active log, may include glued lines); **~14 on 2026-12-06**; **33 on 2026-12-07** (full day); **~35 by ~16:30 on 2026-12-08 (full day so far)**. Still all `subscriptions/listen` with `OperationCanceledException` in `McpSessionHandler.SendMessageAsync`, elapsed times of ~13 min to ~61 min, i.e. long-poll subscriptions torn down by the client. With Redis and database families gone on 12-07/12-08, this is now the second-largest family by count, though its severity is unchanged (noise, not a fault).
- The 2026-12-01 record shows `Method = subscriptions/listen` and about 80 seconds elapsed before cancellation — much shorter than the hour-long waits seen earlier, so the pattern is "long-poll cancelled whenever the client session ends", not a fixed timeout.
- The 2026-11-29 records still name `subscriptions/listen`; one shows ~3,654,309 ms (about 60.7 min) before cancellation, so the long-poll pattern is unchanged.
- The elapsed time shows the request stayed open for roughly an hour before cancellation.
- Cancellation surfaced in `SendMessageAsync`, consistent with the client or session going away rather than a server-side fault.

## Root cause

A long-lived `subscriptions/listen` request was still waiting when its cancellation token fired. The framework logs any handler exception at WARN, including a cooperative cancellation caused by normal client disconnect or session timeout. The log does not carry enough evidence to distinguish those two, so the cause is stated as cancellation of a long-poll request, not a specific trigger.

## Impact

- One WARN per cancelled long-poll, regardless of whether the cancellation was expected.
- No confirmed loss of subscriptions; the reconcile/reconnect path is outside this log record.

## Resolution

1. Classify `OperationCanceledException` from `subscriptions/listen` as DEBUG/Information when the cancellation token is the host's stopping token or the client session is gone.
2. Keep WARN for cancellations with an unexpected cause.
3. Add a test covering both expected and unexpected cancellation paths.
4. Emit an explicit session-lifecycle event instead of relying on a handler exception for observability.

## Prevention

- Add periodic heartbeat on long-lived MCP subscriptions so dead clients are detected before the handler waits an hour.

## Related Issues

- None known. Other 2026-11-28 signatures are unrelated.
