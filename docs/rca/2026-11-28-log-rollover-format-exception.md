# RCA: Daily Log Rollover FormatException in Background Service

**Date:** 2026-11-28 (first seen 00:00:53 UTC+7)
**Severity:** Medium — daily log rollover background service faults at day boundary
**Status:** New; one observed occurrence
**Scope:** This workspace (Development). No client-workspace identifiers recorded.

**Identifier policy:** local filesystem paths and process details are redacted; evidence uses process IDs, method names and exception text only.

---

## Summary

At the midnight boundary, `DailyLogRollerService.ExecuteAsync` faulted with:

```
System.FormatException: Input string was not in a correct format.
Failure to parse near offset 75. Expected an ASCII digit.
   at System.String.Format(String format, Object arg0, Object arg1, Object arg2)
   at Serilog.Debugging.SelfLog.WriteLine(String format, Object arg0, Object arg1, Object arg2)
   at Eling.Core.Logging.RollingDailyFileSink.PerformRolloverWithCrossProcessLock(DateTime today)
   at Eling.Core.Logging.RollingDailyFileSink.Rollover(DateTime newDate)
   at Eling.Core.Logging.RollingDailyFileSink.CheckRollover(DateTime targetDate)
   at Eling.Backend.Mcp.DailyLogRollerService.ExecuteAsync(CancellationToken stoppingToken)
```

The host logged `BackgroundService failed` with `EventId = BackgroundServiceFaulted`, `ProcessId = 5792`, `AspNetEnvironment = Development`.

## Evidence

- `backend.jsonl`, literal `contains = "BackgroundService failed"` → `filteredTotal = 1` at 09:38 UTC+7 on 2026-11-28.
- Full stack points to `RollingDailyFileSink.cs:191` inside `PerformRolloverWithCrossProcessLock`, reached from `Rollover` (line 109) and `CheckRollover` (line 97).
- The failing call is a three-argument `Serilog.Debugging.SelfLog.WriteLine` during the cross-process rollover path.

## Root cause

A format string passed to `SelfLog.WriteLine` is inconsistent with its arguments: the parser reached offset 75 and expected an ASCII digit but found something else. This is a formatting bug in the rollover diagnostic message, not a disk failure. It is time-triggered (midnight rollover) and therefore appears once per day at most until fixed.

Because the exception escapes the background service's loop, the roller stops for that process; rollover may be incomplete and Serilog self-log output is lost.

## Impact

- Daily log rollover can fail for the affected process, leaving rollover state inconsistent.
- One ERROR record per affected process per day, at the least useful moment (midnight).

## Resolution

1. Inspect the `SelfLog.WriteLine` call at `RollingDailyFileSink.cs:191` and correct the format string or argument count.
2. Wrap the diagnostic call so a malformed self-log cannot fault the roller.
3. Add a unit test that runs rollover with Serilog self-log enabled and asserts no exception.
4. Verify the next midnight boundary produces a new `backend-YYYY-MM-DD.jsonl` and no `BackgroundService failed`.

## Prevention

- Treat all `SelfLog` writes as best-effort with a try/catch at the sink boundary.
- Add a startup assertion that the configured daily-file sink resolves the correct date.

## Related Issues

- None known. The other 2026-11-28 signatures (frontend dev healthcheck, skill catalog scan, MCP request cancellation) are unrelated.
