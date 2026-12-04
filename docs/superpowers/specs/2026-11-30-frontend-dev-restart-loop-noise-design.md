# Design: FrontendDev restart-loop noise and probe/kill race

**Date:** 2026-11-30
**Status:** Approved 2026-11-30
**Source:** `docs/rca/2026-11-26-frontend-dev-stderr-noise.md`, full-day 2026-11-30 log evidence

## Intent and why

The 2026-11-30 backend log has 731 `[pnpm-dev:err]` WARN and 161 `[healthcheck]` WARN records from the frontend dev supervisor. They bury genuine warnings. One subset is also a real defect: after a planned restart, the supervisor warns that netstat found no port owner, even though killing its own tree is exactly what freed the port.

## Evidence

- `StartFrontend` forwards every stderr line with `LogWarning("[pnpm-dev:err] {Line}")`. One HMR failure is three lines: the error, `  code: 'GenericFailure'`, and `}`. It repeats every few seconds during an HMR loop.
- `ReconcileOnceAsync` logs `re-probing before kill` at WARN on every listening-but-silent round below `SilentProbeThreshold`. The streak resets between such rounds (the frontend answers one probe, misses the next), so the same warning repeats for minutes without a kill.
- `ApplyActionAsync` calls `KillOwnSpawn`, then `KillProcessTreeOnPortAsync` unconditionally. By then 4427 is usually free, so netstat returns no PIDs and the `no owner PID` warning fires on the happy path. `WaitForPortFreeAsync` already re-checks the port afterwards — the netstat check should use the same discipline.

## Goals

- Keep raw stderr available at DEBUG; stop flooding WARN with structural lines and per-line duplication.
- Make the exit warning carry one useful line instead of many.
- Emit one WARN-level event per restart, with planned restarts at Information.
- Skip the netstat owner lookup when killing our own tree already released the port.

## Non-goals / anti-goals

- Do **not** change when the loop decides to restart (`FrontendReconcile.Decide`, `SilentProbeThreshold`, grace period stay as they are).
- Do **not** touch the underlying Next.js HMR `conflicting effects` error — that is a frontend issue, not a supervisor issue.
- Do **not** add a generic log suppressor; it would hide unrelated warnings from other subsystems.

## Constraints

- Pure policy helpers stay in `FrontendReconcile` so they are testable without spawning processes or binding ports.
- Tests are written first (red), then production code (green), per TDD.
- Build/test use the repo's isolated-output convention because the dev `dotnet watch` process shares `obj/`.

## Approaches

1. **Classify at the source (picked).** Filter blank/structural stderr lines, forward the rest at DEBUG, keep the last meaningful line for the single exit WARN, lower planned-restart and re-probe messages to Information/Debug, and gate the netstat kill on a fresh `IsPortListeningAsync` check. Small, local, testable, no change to restart policy.
2. **Generic repeating-log suppressor in the logging sink.** Would collapse duplicates across the whole backend. Rejected: hides unrelated warnings and cannot distinguish a structural stderr line from a real one.
3. **Change the health probe / raise the silent threshold.** Could reduce flapping, but changes when a hung frontend is killed and risks missing real hangs. Rejected: larger blast radius than the noise problem warrants.

## How it will be built

- `FrontendReconcile.IsNoisyStderrLine(string?)` — pure predicate for blank/brace/bracket/`at ` stack-frame lines.
- `FrontendReconcile.IsPortOwnerKillNeeded(bool portStillListening)` — pure predicate capturing the race invariant: netstat is only useful when the port is still bound after killing our tree.
- `FrontendDevSpawner`: stderr delegate filters, logs at DEBUG and records the last meaningful line in a per-spawn tail; exit WARN includes that one line. Re-probe and planned-restart messages move to Debug/Information. `ApplyActionAsync` re-checks the port before calling `KillProcessTreeOnPortAsync`.
- Tests: filter predicate (including real error lines), kill-needed predicate, and tail behaviour that ignores noise and keeps the last meaningful line.

## Verification

- Run the new tests first and confirm they fail for the missing helpers.
- Run the full `Eling.Backend.Tests` suite after the change and report any pre-existing failures by name.
- Re-read the active log after a supervisor cycle; expected: no per-line `[pnpm-dev:err]` WARN, no `re-probing before kill` WARN, and no `netstat named no owner PID` after a planned restart.
