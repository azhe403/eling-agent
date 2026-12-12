# RCA: Semantic Judge Provider Returns HTTP 530

**Period:** 2026-11-17 (first recorded, in memory notes) → 2026-12-12 (recurring)
**Severity:** Low–Medium — no request fails, but memory-save dedup judging and recall digests silently degrade to heuristics
**Status:** Open
**Scope:** Every backend process that calls the configured OpenAI-compatible judge provider (Development and Production). Identifiers reduced to correlation ids.

**Identifier policy:** provider host, API keys, usernames, client workspace names and local paths are redacted. Evidence uses operation names, correlation ids, process IDs and status codes only.

---

## Summary

```
{Operation} call failed after {ElapsedMs} ms for {ItemCount} item(s)
System.ClientModel.ClientResultException: Service request failed.
Status: 530 (<none>)
   at OpenAI.Chat.ChatClient.CompleteChatAsync(...)
   at Eling.Backend.Judging.ProviderSemanticJudge.CompleteChatAsync(...)
```

`SourceContext = Eling.Backend.Judging.ProviderSemanticJudge`, `Operation` = `Judge` (memory-save near-duplicate judging, 5 items) or `Recall summary` (overflow digest, ~10 items). Correlation ids are `mcp-…`, i.e. triggered by MCP tool calls.

| Log day | Count |
|---------|-------|
| 2026-11-17 | 2 (first noted) |
| 2026-12-06 | ~2 |
| 2026-12-07, full day | 13 |
| 2026-12-08, full day so far | 20 |
| 2026-12-09, to ~16:20 | **10** (clustered at 15:47–15:49 across several Production backends; both `Judge` and `Recall summary`) |
| 2026-12-09, full day | **29** |
| 2026-12-10, to ~16:20 | **4** (a new inner shape: `Polly.Timeout.TimeoutRejectedException` after a 23 s budget, wrapping a `SocketException (995)` on a stalled TLS read; the provider stopped answering entirely, not just 530) |
| 2026-12-10, full day | **11** |
| 2026-12-11, to ~16:20 | **7** (a third shape: `ClientResultException` HTTP 502 Bad Gateway from the provider edge) |
| 2026-12-11, full day | **18** |
| 2026-12-12, to ~16:36 | **1** |

Elapsed times range from under 0.5 s (fast refusal) to ~27 s (refusal after the escalated retry timeout).

## Mechanism (from code, `ProviderSemanticJudge.cs`)

1. The Polly pipeline is circuit breaker → retry (1 attempt, 200 ms exponential) → timeout. `ClientResultException` is handled by both, so a 530 is retried once.
2. If the retry also fails, `CompleteChatAsync` catches `Exception`, logs the WARN above **once per call**, and rethrows.
3. The caller falls back: memory save records `reason: "judge-failed: ClientResultException ... 530; fell back to the heuristic decision"`, and recall serves a heuristic overflow digest instead of a judge-written one. This fallback was observed directly in memory-save responses on 2026-12-06 and 2026-12-08.

## Root cause

HTTP **530** is not an application status from an OpenAI-compatible API. It is the status a CDN edge returns when it cannot reach the origin (typically a tunnel or origin that is down or unregistered). The judge endpoint is therefore intermittently **unreachable behind its edge**; the fault is on the provider side, not in Eling. Which origin and why are **not provable** from these logs: the response body is not logged and the host is redacted by policy.

## Impact

- No user-visible request fails.
- Near-duplicate detection on memory save falls back to the heuristic, so duplicates or wrong supersede decisions become more likely during 530 windows.
- Recall overflow digests are heuristic instead of judge-written (`source: "heuristic"`).
- WARN volume grows with MCP traffic, not with distinct problems.

## Resolution

1. Check the judge provider's endpoint and its edge/tunnel status; 530 means the origin behind the edge is down.
2. Make the degradation visible: count judge failures and circuit-open time on the dashboard instead of inferring them from WARN.
3. After the first failure in a window, log further identical failures at DEBUG (rate-limit per provider), since the fallback is already the designed behavior.
4. Consider not retrying 530 at all (edge says the origin is gone), letting the circuit breaker open sooner.

No code was changed during this triage.

## Prevention

- A test that returns 530 from a fake provider and asserts: one WARN per window, heuristic fallback, and the reason string surfaced to the caller.

## Related Issues

- None of the other RCAs share this provider. The `Apiker reimport` connection-refused shape on 2026-12-08 is an unrelated local endpoint.
