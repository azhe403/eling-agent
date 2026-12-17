# RCA: Detached Shell Jobs Cannot Break Away From the Host Job Object

**Period:** 2026-12-16 (first full day observed)
**Severity:** Medium–High — a job started as "detached" still dies with its host, which defeats the point of background jobs and can take the dashboard dev server down on a host restart
**Status:** Open
**Scope:** Backend processes of this workspace launched under the dev relay's job object. Identifiers reduced to job ids and error codes.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses job ids, process ids, error codes and method names only.

---

## Summary

```
Shell job {JobId} could not break away from this host's job object (error {Error}); launching as an ordinary child.
```

`SourceContext = Eling.Backend.Shell.ShellJobLauncher` (source line 284), `Error = 5` (`ERROR_ACCESS_DENIED`), `AspNetEnvironment = Development`.

| Log day | Count |
|---------|-------|
| 2026-12-15, full day | 0 |
| 2026-12-16, full day | **265 WARN** |
| 2026-12-17, to ~16:32 | **0** |

## Root cause

A Windows **job object** groups processes so the OS can act on the whole tree at once - typically with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, so everything in it dies when the last handle closes. The dev relay that starts the backend puts it in such a job. When `ShellJobLauncher` tries to start a long-running job with breakaway so it can outlive the host, `AssignProcessToJobObject` / the breakaway creation is refused with error 5 because the containing job does not allow breakaway (`JOB_OBJECT_LIMIT_BREAKAWAY_OK` is not set, or nesting rules forbid it).

The launcher degrades gracefully - it starts the job as an ordinary child and says so - but that child stays inside the host's job. On a host exit or restart, `KILL_ON_JOB_CLOSE` kills it too, so a "detached" job is only detached in name. Which job is the containing one, and whether `KILL_ON_JOB_CLOSE` is set on it, comes from the relay's setup (memory notes the relay creates a job with `KILL_ON_JOB_CLOSE`); the log record itself carries only the error code.

Why the records stop on 12-17 is not proven: the relay or launcher may have changed, or no long-running job was started in that window.

## Impact

- Background work started from a session (dev servers, long builds, test runs) is silently tied to the host's lifetime.
- 265 identical WARN records in one day.
- A restart of the dashboard owner can kill the dashboard dev server it was supposed to keep detached.

## Resolution

1. Let the containing job allow breakaway (`JOB_OBJECT_LIMIT_BREAKAWAY_OK`) in the dev relay, or start shell jobs from a process outside that job.
2. Verify with a job that outlives a host restart.
3. Rate-limit the WARN once (it repeats per started job) - one record per window is enough.

No code was changed during this triage.

## Prevention

- A test that launches a detached job inside a breakaway-restricting job and asserts either successful breakaway or a single clear warning, plus a manual check that the job survives the host.

## Related Issues

- The shell-job registry limitation (a record can reconcile to Lost while grandchildren still hold a port) is the same lifetime confusion from the other side.
