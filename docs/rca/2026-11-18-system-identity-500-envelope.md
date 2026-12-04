# RCA: System Identity Endpoint Returns 500 Envelope On Cancelled Git Read

**Date:** 2026-11-18 (first recorded) → 2026-12-03 (recurring)
**Severity:** Low — one identity lookup fails; no confirmed effect on other endpoints
**Status:** Open; **55** full-day on 2026-12-01, **9** on 2026-12-02 so far, **14** on 2026-12-03 so far
**Scope:** Shared production log; this workspace and one client workspace on the first day. Client identifiers are omitted.

**Identifier policy:** local filesystem paths, hosts and client workspace names are redacted. Evidence uses the HTTP route, method names, process IDs and exception text only.

---

## Summary

The backend logged:

```
Unhandled exception ({Method} {Path}); answered with a 500 envelope instead
System.OperationCanceledException: Command execution canceled.
   at CliWrap.Command.ExecuteAsync(...)
   at Eling.Backend.Identity.GitConfigReader.ReadGlobalAsync(...)
   at Eling.Backend.Identity.GitIdentityService.GetIdentityAsync(...)
   at Eling.Backend.Controllers.SystemController.GetIdentityAsync(...)
```

The route is `GET /api/system/identity`. The failing step is the `git config` read behind `GitConfigReader.ReadGlobalAsync`; `ApiEnvelopeMiddleware` catches the exception and returns a 500 envelope rather than letting it escape.

## Evidence

- Active `backend.jsonl`, literal `contains = "Unhandled exception ("` → `filteredTotal = 2` at 08:38 and 08:51 UTC+7 on 2026-12-01, both `Warning`, both `Method = GET`, both from one process ID in a client workspace context.
- The underlying process in both records was a `git.exe` child that was forcefully terminated while `CliWrap.Buffered` was reading it.
- `SourceContext = Eling.Backend.Bootstrap.ApiEnvelopeMiddleware`. The raw record contains an absolute path in a stack frame; it is intentionally not reproduced here.
- Earlier day: six occurrences on 2026-11-18 were recorded in the project memory, so 2026-11-18 is used as the first-occurrence date. The archived log for that day is no longer present, so its exact counts cannot be re-verified.

**17:19 re-read:** `Unhandled exception (` → 48, **full-day re-read on 2026-12-02: 55**; **2026-12-02 so far: 9** (identity route in sampled records; active log may include glued lines); and a filter on the identity route with the same source context also returns 48, so every unhandled-exception record that day is this issue. The latest record (17:14) comes from the development backend of this workspace, so the problem is not limited to one client workspace context. The dashboard calls this route from the `use-host-identity` hook; a browser aborting the request on reload or navigation is a likely trigger, not verified.

## Root cause

`GET /api/system/identity` reads Git identity via an external `git config` command. When that child process is terminated — for example by cancellation of the request or by an unrelated process cleanup — `CliWrap` throws `OperationCanceledException`. The exception is not a bug in Git identity parsing; it is the normal signal for a killed child process, but it reaches the API as an unhandled exception and is logged at WARN before the middleware converts it to a 500 response.

## Impact

- The identity endpoint returns a 500 envelope for that request.
- Up to 48 warnings in one day; no evidence of wider outage or data loss.

## Resolution

1. Treat `OperationCanceledException` in `GitConfigReader.ReadGlobalAsync` as a cancelled request: let the request pipeline answer with an appropriate cancellation status instead of routing it through the unhandled-exception path.
2. Use the already-configured request cancellation token consistently through `CliWrap` so an externally killed child is observed as cancellation, not as an unexpected exception.
3. If identity is optional for the caller, return a neutral identity payload and log at DEBUG rather than emitting a WARN.

## Prevention

- Add a test that cancels a `GitConfigReader` read while the child process is running and asserts the API response is not a 500 envelope.
- Add a bounded timeout to the Git identity read so a hung `git config` cannot hold the request open indefinitely.

## Related Issues

- MCP `subscriptions/listen` cancellations in `2026-11-28-mcp-request-handler-cancel.md` are also `OperationCanceledException` at WARN, but they occur in a long-poll handler in a different subsystem.
- Promotion port timeout storm is unrelated; it shares only the same active log file.
