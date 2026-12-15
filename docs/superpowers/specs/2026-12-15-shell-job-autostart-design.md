# Shell Job Auto Start Design

**Date:** 2026-12-15
**Status:** Approved (user request, Docker restart-policy semantics)

## Intent

Some services must run whenever Eling runs and come back when they crash. Give every shell job a persistent restart policy, and a supervisor in the dashboard-owner host that starts, adopts and restarts jobs accordingly. The dashboard sets the policy per job.

## Goals

- `ShellJobRestartPolicy` on `ShellJobRecord`, persisted in the existing registry: `Off` (default), `Always`, `UnlessStopped`, `OnFailure`.
- Supervisor in the owner host: at start it starts policy jobs, adopts jobs still running, then watches exits and restarts per policy with backoff.
- API to set the policy per job; the policy rides the existing record responses.
- Dashboard: policy dropdown plus an auto-start indicator per row, for running and stopped jobs.

## Semantics (Docker)

| Policy | At Eling start | After a crash / exit | After a manual stop |
|---|---|---|---|
| `Off` | no | no | no |
| `Always` | yes, even if stopped by hand | yes | not in this run; yes at the next Eling start |
| `UnlessStopped` | yes, except when the last stop was manual | yes | no, and no at the next Eling start |
| `OnFailure` | no | only on a non-zero or unknown exit code | no |

- A manual stop is `StopReason == "stopped-by-user"` on the record.
- Backoff: 1 s doubling to 60 s per job, reset after a run of 10 s or more; kept in memory, so an Eling restart resets it.
- A policy restart keeps the same record: id, log (appended), exit file, environment sidecar, tag and policy. Adoption after an Eling restart is by id plus pid/start ticks, the registry being the authority.

## Design

### Model

- `Eling.Core.Shell.ShellJobRestartPolicy` enum: `Off`, `Always`, `UnlessStopped`, `OnFailure`.
- `ShellJobRecord.RestartPolicy` (`Off` for old registry entries), serialized in `registry.json` and in the REST answers.

### Launcher

`ShellJobLauncher.Start` gains an optional `restartOf` id and an `appendLog` flag: with `restartOf` it updates that record after the launch (pid, start ticks, `Running`, new `StartedAt`, cleared `FinishedAt`/`ExitCode`/`StopReason`) instead of adding a row, and the generated script appends to the log so the crash output survives.

### Supervisor

`ShellJobSupervisor` in `Eling.Backend.Shell`, started by `DashboardRoutes` in owner mode (like the watchers), one `PeriodicTimer` loop every 2 s; `ReconcileOnce()` is internal so tests drive it directly.

Each tick, for every record whose policy is not `Off`:

1. `Running` and pid live: adopted, nothing to do.
2. First tick of this host: `Always` and `UnlessStopped` start (the latter skipped when the last stop was manual); `OnFailure` waits.
3. Later ticks, on an observed exit: `OnFailure` restarts only a non-zero or unknown exit; `Always` and `UnlessStopped` restart; a manual stop is honored by all.
4. Before a restart: backoff window, then `ShellGuard.Validate(command, workingDirectory, enforceDirectoryBoundary: false)`; a refusal is logged and skipped.

### API

`PUT /api/shell/jobs/{id}/policy` with `{ "policy": "Always" }` updates the record and returns it; unknown id 404, invalid value 400. Reading is `GET /api/shell/jobs/{id}`.

### Dashboard

A policy `Select` in the selected-job toolbar (all statuses) calls the new client function, and each row shows the policy as a badge when it is not `Off`.

## Non-goals

- No desktop parity in this change (follow-up).
- No max-retries variant of `on-failure`, no per-policy delay options, no policy inheritance for child jobs.
- No change to the shell sandbox or the existing restart route.

## Verification

- Core/store: policy round-trips through the registry.
- Supervisor: start on `Always`/`UnlessStopped`, skip `UnlessStopped` after manual stop, `Always` after manual stop at next start, `OnFailure` only on failure, adopt a running job without a second spawn, backoff grows and resets.
- API: set/get, 404, 400.
- UI: dropdown calls the endpoint, badge renders, disabled without a selection.
