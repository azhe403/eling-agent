# RCA: HTTP Host Crash Loop on an Unresolvable Web-Push Store

**Period:** 2026-12-16 (first recorded)
**Severity:** High — the dashboard HTTP host never starts while the condition lasts; 64 identical ERROR records in one morning
**Status:** Open
**Scope:** One Development backend process of this workspace. Identifiers reduced to service type names and process ids.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses service type names, exception text and process ids only.

---

## Summary

```
HTTP host crashed on attempt #{Attempt}; retrying after jitter
System.AggregateException: Some services are not able to be constructed
   (Error while validating the service descriptor 'ServiceType: Eling.Backend.Notifications.IWebPushSender ...':
    Unable to resolve service for type 'Eling.Core.Notifications.IWebPushSubscriptionStore'
    while attempting to activate 'Eling.Backend.Notifications.WebPushSender'.)
```

`SourceContext = Eling.Backend.HttpLoop`, `AspNetEnvironment = Development`, attempts numbered up to 49.

| Log day | Count |
|---------|-------|
| 2026-12-15, full day | 0 |
| 2026-12-16, to ~16:29 | **64 ERROR** |
| 2026-12-16, full day | **128 ERROR** |
| 2026-12-17, to ~16:32 | **0** (the missing registration was not hit again) |
| 2026-12-17, full day | **0** |
| 2026-12-18, to ~16:19 | **0** |

## Root cause

`WebPushSender` (singleton) and `WebPushDispatcher` (singleton) take `IWebPushSubscriptionStore`, and that interface has **no DI registration** in the build that ran. ASP.NET Core validates the service graph when the provider is built (`ValidateOnBuild`), so `WebApplicationBuilder.Build()` throws before Kestrel ever binds.

The second half of the problem is the retry policy: `HttpLoop` treats the failure like a transient host crash and retries with jitter indefinitely (attempt 49 and counting). A missing registration is deterministic - every retry rebuilds the same broken provider - so the loop can never succeed; it only multiplies the error record and keeps the dashboard down.

The running binary may have been a mid-change build of the notifications feature: the service is Development-only, and this workspace has concurrent sessions. The log alone cannot say whether the missing registration is a defect in committed source or in uncommitted work, so that is stated as unknown rather than assumed.

## Impact

- The dashboard HTTP host of that process never serves; every dependent UI call fails while the loop runs.
- 64 ERROR records in one morning, all identical apart from the attempt number.

## Resolution

1. Register an `IWebPushSubscriptionStore` implementation (file-backed, alongside the other notification stores) in the service collection that builds the dashboard host, or make the web-push sender take an optional/lazy dependency so its absence cannot break host construction.
2. Classify host-build failures: a DI validation exception is a configuration error and must fail fast with one ERROR, not enter the jitter retry loop. Only bind/port failures should retry.
3. Add a startup test that builds the dashboard host's service provider so a missing registration fails in CI, not in a crash loop.

No code was changed during this triage.

## Prevention

- The service-provider validation test in item 3 is the real guard; the crash loop hid a deterministic error behind retries.

## Related Issues

- `2026-11-29-dashboard-lease-expired-heartbeat.md` - also surfaced `Hosting failed to start`, but from a cancelled Kestrel bind, not a DI validation failure.
