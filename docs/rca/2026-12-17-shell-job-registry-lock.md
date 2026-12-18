# RCA: Shell-Job Registry Lock Contention

**Period:** 2026-12-17 (first observed) → 2026-12-18 (ongoing)
**Severity:** Medium — the supervisor skips reconciliation and `shell_job_wait` fails with an unhandled exception while another process holds the registry lock
**Status:** Open
**Scope:** Shared log; every backend process on the machine shares one shell-job registry. Identifiers reduced to correlation ids.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and local paths are redacted. Evidence uses process ids, correlation ids, method names and exception text only.

---

## Summary

```
Shell job supervisor could not read the registry.
System.IO.IOException: The process cannot access the file '...\shell-jobs\registry.json.lock' because it is being used by another process.
   at Eling.Backend.Shell.ShellJobStore.AcquireLock()
   at Eling.Backend.Shell.ShellJobSupervisor.ReconcileOnce()
```

and the same lock surfacing to an agent as

```
Tool 'shell_job_wait' threw an unhandled exception.
   at Eling.Backend.Shell.ShellJobStore.AcquireLock()
   at Eling.Backend.Mcp.Tools.ShellJobTools.WaitAsync(...)
```

| Log day | Count |
|---------|-------|
| 2026-12-16, full day | 0 |
| 2026-12-17, full day | **6** (supervisor) |
| 2026-12-18, to ~16:19 | **41** (supervisor) + **1 ERROR** (`shell_job_wait`) |

## Root cause

The shell-job registry is one machine-global file, and `ShellJobStore` guards it with an exclusive lock file. `AcquireLock` opens that lock with no share mode and, when another process holds it, throws immediately instead of waiting. Several backend processes (one per workspace, plus the supervisor's periodic reconciliation) hit the same lock, so a normal burst becomes a sharing violation. In the sampled records the holder is not named, so which process held it is not identifiable from the log.

Two consequences:
- The supervisor's `ReconcileOnce` pass is skipped (logged as WARN, retried on its next interval).
- A `shell_job_wait` call in that window escapes as an **unhandled** tool exception (ERROR) instead of a typed "registry busy, retry" answer.

## Impact

- Reconciliation is delayed, so a dead job's row can stay `Running` for another interval.
- One failed agent tool call per collision; no corruption (the lock is held by the other writer, so nothing is written half-way).

## Resolution

1. Give `AcquireLock` a bounded wait with short backoff (for example up to 2 s, 10-25 ms steps) before giving up, the same shape as the lease and cache stores.
2. Map the exhausted wait to a typed tool error (`registry_busy`) instead of an unhandled exception, so `shell_job_wait` answers instead of faulting.
3. Reduce the lock's share mode to `FileShare.Read` where the operation is only a read, so concurrent readers do not exclude each other.

No code was changed during this triage.

## Prevention

- A test that holds the registry lock, then asserts a read waits and succeeds, and that an exhausted wait yields the typed error.

## Related Issues

- `2026-12-11-codebase-index-database-locked.md` and `2026-11-25-docs-index-failures.md` - the same "several processes, one SQLite/file resource, no busy timeout" shape in other subsystems.
