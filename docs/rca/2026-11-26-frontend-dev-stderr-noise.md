# RCA: Frontend Dev stderr and Healthcheck Noise

**Date:** 2026-11-26 → 2026-11-30 (ongoing)
**Severity:** Low — log noise, with real frontend restarts on 2026-11-28 through 2026-11-30
**Status:** Fix applied 2026-11-30 in the working tree; not committed; live log recheck pending a backend restart
**Scope:** This workspace (Development). No client-workspace identifiers recorded.

**Identifier policy:** hosts, local paths and client identifiers are redacted; evidence uses process IDs and literal stderr text only.

---

## Summary

The `FrontendDev` wrapper forwards raw stderr lines from the Next.js dev process and logs its own healthcheck decisions, both at WARN.

| Log day | `[pnpm-dev:err]` | `[healthcheck]` | Restart observed |
|---------|------------------|-----------------|------------------|
| 2026-11-26 10:15 | 50 | — | — |
| 2026-11-26 17:08 | 294 | — | — |
| 2026-11-27 17:07 | 580 | — | — |
| 2026-11-28 09:38 | 3 | 6 | yes |
| 2026-11-29 17:44 | 14 | 15 | yes |
| 2026-11-30 17:04 | 735 | 161 | yes |

The drop on 2026-11-28 is a log-day boundary, not a fix. Both 2026-11-28 and 2026-11-29 show healthcheck-driven restarts of port 4427; 2026-11-29 also forwards a Next.js "Slow filesystem detected" warning with a local `.next/dev` path, which is redacted here.

## Evidence

- `backend.jsonl` literal `contains` counts (`filteredTotal`): `[pnpm-dev:err]` → 3, `[healthcheck]` → 6, `pnpm dev:frontend exited` → 1 on 2026-11-28.
- Forwarded stderr lines: `$ next dev -H 0.0.0.0 -p 4427`, `$ pnpm --prefix <frontend-dir> dev`, previously `code: 'ECONNRESET'`, `Error: socket hang up`, `at ignore-listed frames {` and empty strings.
- Healthcheck sequence on 2026-11-28: `port 4427 silent (0/2)`, `silent (1/2)`, `killing and restarting pnpm dev`, `stayed silent for 2 probe(s); killing the hung frontend`, `netstat named no owner PID for port 4427`, then `pnpm dev:frontend exited (-1); the reconcile loop will handle it`.
- `SourceContext: Eling.Backend.FrontendDev`, `AspNetEnvironment: Development`, `CorrelationId: -`. Process IDs include 45028, 20408, 23376, 5792, 2716, 16716, 19984, 1728.
- On 2026-11-29 the healthcheck killed and restarted port 4427 twice (pids 16716, 19984) before the day's final stderr lines from pid 1728.

## Root cause

Two mechanisms:

1. Every stderr line from the dev process is forwarded at WARN, including startup banners, blank lines and stack-frame markers. One `ECONNRESET` event becomes several WARN records.
2. The port-4427 healthcheck escalates from re-probe to kill after two silent probes. On 2026-11-28 the holder had already exited between probe and kill (`netstat named no owner PID`), so the kill produced a non-zero pnpm exit that the reconcile loop then handled. This is a real restart, not just logging noise.

## Impact

- Hundreds of low-value WARN records per active day, hiding genuine warnings.
- On 2026-11-28 the frontend dev server was killed and restarted; brief UI unavailability is plausible but was not verified in a browser.

## Resolution

1. Forward stderr at DEBUG by default; promote to WARN only when the process exits unexpectedly or a health probe fails.
2. Drop blank lines and stack-frame markers before forwarding; coalesce a burst into one record.
3. Make the healthcheck re-check PID ownership immediately before killing, so an already-exited holder does not produce a spurious kill/exit pair.
4. Log expected restarts at Information, not WARN.

## Prevention

- Add tests for empty lines, stack-frame markers, burst coalescing, and the probe/kill race.
- Keep raw stderr available at DEBUG so reducing log level does not lose diagnostics.

---

## Fix applied (2026-11-30)

Approved design: `docs/superpowers/specs/2026-11-30-frontend-dev-restart-loop-noise-design.md`.

- `FrontendReconcile.IsNoisyStderrLine` drops blank lines, bare delimiters and `at ` stack-frame markers. `FrontendDevSpawner` forwards the remaining stderr lines at DEBUG; raw output is retained but no longer floods WARN. A per-spawn `FrontendStderrTail` keeps the last meaningful line, and the single exit warning now includes it.
- The unproven-silence `re-probing before kill` message moved to DEBUG; both planned kill/restart announcements moved to Information. Restart policy (`Decide`, `SilentProbeThreshold`, startup grace) is unchanged.
- `ApplyActionAsync` re-checks port 4427 after killing its own tree and only runs the netstat owner lookup when the port is still bound. The `netstat named no owner PID` message moved to DEBUG because a free port after our own kill is the expected outcome. The existing `WaitForPortFreeAsync` still aborts a respawn if a holder survives.
- New tests cover the stderr filter, the kill-needed predicate, and the stderr tail; they were written and seen failing before the production change.

### Verification

- Focused suite `FrontendReconcileTests|FrontendStderrTailTests`: **45 passed / 0 failed** with `--artifacts-path .artifacts`.
- Full `Eling.Backend.Tests` suite (`dotnet test tests/Eling.Backend.Tests/Eling.Backend.Tests.csproj --artifacts-path .artifacts --no-build`): **1403 passed / 6 failed / 1409 total, then aborted** because the test host crashed. All six failures belong to other sessions' uncommitted work, not to this change:
  - `CodeOrganizationConventionTests.MultiTypeFiles_AreOnlySmallDtoGroups` — grouped types in the Apiker model file.
  - `Shell.ShellJobToolTests.Start_ReturnsJobIdAndPid`, `Shell.ShellJobToolTests.Stop_TreeTerminatedAndRecordStopped` — missing JSON property in the shell-job tool response.
  - `Shell.ShellJobLauncherTests.LogFile_ExistsBeforeCommandFinishes`, `ExitFile_RecordsNonzeroExit`, `Command_RunsInWorkingDirectory` — log/exit files absent.
  - The three `RecallToolTests` failures seen earlier in the day did not recur in this run.
- Because the run aborted, the full suite did not complete; the focused suite is the reliable green signal for this fix.
- Live log recheck: DevRelay's file watcher rebuilt the backend into `.bin-dev-b` at 17:31:32 (newer than both source edits at 17:20/17:22) and restarted it at 17:31:34. The new backend (one process ID) is actively supervising: `[pnpm-dev] GET / 307` Information records at 17:44–17:45 and Debug lease renewals confirm the rebuild is live.
  - The recurring HMR error now appears from the new process at **Debug** level (two lines: the message and `code: 'GenericFailure'`); the closing `}` line is gone, confirming the structural-line filter.
  - No new `[healthcheck]` WARN and no new `netstat named no owner PID` from the new process; the last such records belong to the pre-restart process at 15:02–15:22. At 18:09 onward the new log levels were confirmed live: the re-probe line is Debug and both kill/restart announcements are Information.

## Post-fix observation (2026-11-30 evening) — availability gap remains

The log-noise fix worked, but it did **not** remove the frontend availability gaps. Between 18:09 and 20:31 backend generations changed repeatedly (several distinct process IDs), and each generation that inherited a frontend saw two silent probes and killed it. The last cycle killed 4427 at 20:31:22 and the replacement `next dev` only bound the port at 20:32:30 — roughly a 68-second window with no listener. A further DevRelay rebuild at 20:33:03 left 4417 unbound until about 20:33:55, so both dashboard endpoints were briefly unavailable at once.

At 20:33:59 both endpoints were up again: 4427 returned 307, 4417 `/health` returned 200, and the current frontend process had started at 20:32:30.

The remaining gap is a different problem from the one fixed here: the supervisor's two-probe kill is doing what it was designed to do when `/` stops answering, but `next dev` takes about a minute to rebind. Reducing the gap means either not killing a frontend inherited from a previous backend generation on such thin evidence, or fixing the underlying Next.js HMR `conflicting effects for the same key` error that makes `/` stop answering. Both are out of scope of the log-noise fix.

## Root cause of the HMR error (investigated 2026-11-30)

The error is **Turbopack's Server HMR, not application React code**. Upstream report: [vercel/next.js#102210](https://github.com/vercel/next.js/issues/102210); fix PR [vercel/next.js#102217](https://github.com/vercel/next.js/pull/102217) is open against canary and was not backported to 16.4.x at the time of writing.

Mechanism from the upstream report: multiple routes share one client-entry chunk-list path, but each route gets a differently named async loader chunk. When a request alternates between routes, the chunk list written at that same path changes, so Turbopack sees two conflicting write effects for one key and re-evaluates all server modules. The reported key length is the length of the absolute chunk-list path, which explains the 130-byte key on this machine. The upstream trigger is a dynamic import in `instrumentation-client.ts`; this repo has no such file, but the same shared-lazy-chunk collision is plausible here: the dashboard has many routes and a real dynamic `import("monaco-editor")` in `MonacoSqlEditor.tsx`.

Version facts: this repo pins `next@16.4.5`. Upstream's version table reports zero Server HMR failures on 16.4.6 and failures from canary.31 onward; 16.4.6's release notes list Turbopack dev GC fixes but not this specific HMR fix. Each failed re-evaluate costs a compile spike (one `GET /` took 16.7s against a 10s probe timeout), which is what makes the frontend look silent and triggers the supervisor kill.

Possible remedies, in increasing order of blast radius: patch-upgrade Next to 16.4.6 and re-measure; switch the dev script to `next dev --webpack` to bypass Turbopack HMR; wait for the upstream fix to land in a stable 16.4.x/16.5 release.

### Patch applied (2026-12-01)

The user chose the patch first. `next` and `eslint-config-next` were bumped from 16.4.5 to 16.4.6 with `pnpm --filter eling-dashboard add -E next@16.4.6 eslint-config-next@16.4.6`; `pnpm-lock.yaml` was updated by the same command. Verification: `next --version` reports v16.4.6 and `pnpm --filter eling-dashboard exec tsc --noEmit` passes. No `pnpm build` / `next build` was run while the dev server was up.

The running `next dev` tree was terminated at its supervisor-spawned root so the backend respawned it on the patched install; the new process bound 4427 after 38 seconds. Observations after the restart (about three minutes): zero `conflicting effects` records in the active log, `GET /` probes answered in 55–105 ms at the normal 15-second cadence, and no healthcheck kill. Caveat: this is a short observation window, not proof that the bug is gone permanently; the upstream fix PR is still open against canary, so a recurrence remains possible. The webpack-bypass option was not applied.

## Related Issues

- Database connectivity, promotion port, docs index and the new 2026-11-28 RCAs are separate signatures in the same shared log.
