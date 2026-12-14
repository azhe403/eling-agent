# Shell Job Wait Design

**Date:** 2026-12-14
**Status:** Approved (user: wait for long commands, the way `commit_wait` waits)

## Intent

A long command started with `shell_job_start` can only be followed by repeated `shell_job_log` calls. Add one blocking call, `shell_job_wait`, that returns when the job finishes, the way `commit_wait` blocks on a lease and `port_wait` blocks on a port. The job stays detached: waiting is a read loop over the registry, not a parent-child link.

## Goals

- New MCP tool `shell_job_wait` with `jobId`, optional `timeoutMs` and optional `tail`.
- Blocks until the job leaves `Running` (reconciled from the pid and the exit sidecar) or the timeout runs out.
- A timeout is a result, not an error: `timedOut: true`, the current status, and the job keeps running.
- Returns the final record fields (`status`, `exitCode`, `startedAt`, `finishedAt`, `durationMs`), the waited time, and the log tail (`lines`, `truncated`, `nextOffset`).
- An unknown job (or one forgotten mid-wait) answers the usual `not_found` envelope.
- Cancellation (client disconnect) aborts the wait.

## Non-goals

- No change to `shell_job_start`, the launcher, detach, the registry schema or the REST surface.
- No live streaming during the wait; the dashboard stream stays the live surface.
- No new approval or sandbox gate: waiting reads, it never runs anything.

## Design

`ShellJobTools.WaitAsync(jobId, timeoutMs, tail, cancellationToken)`:

- Limit: `timeoutMs` clamped to `[1000, 600000]`; when omitted, the configured shell default timeout. Same bounds as `shell_execute`.
- Loop: read `ShellJobStore.Get(jobId)` (which reconciles a dead or reused pid and reads the exit sidecar), then delay 250 ms doubling to a 2 s cap, until the status is not `Running` or the limit is reached.
- Tail: `ShellJobStore.ReadTail(jobId, tail ?? 200, configured max output bytes)`.
- JSON answer, camelCase, enum names: `jobId`, `status`, `exitCode`, `startedAt`, `finishedAt`, `durationMs`, `waitedMs`, `timedOut`, `lines`, `truncated`, `nextOffset`.
- Registered in `ToolCatalog` under the diagnostics group and named in the server instructions beside the other `shell_job_*` tools.

## Verification

- `ShellJobToolTests`: a finished job returns at once with its tail; a running job returns after its status changes; a short timeout reports `timedOut` and leaves the job `Running`; an unknown id is `not_found`.
- `ToolCatalogTests` covers the catalog entry, and the `Shell` backend suite runs green.
