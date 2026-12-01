# Shell Job Log Search and Incremental Read — Design

- **Date:** 2026-12-01
- **Status:** Shipped (2026-12-01)
- **Size:** Small
- **Extends:** `2026-11-30-shell-background-jobs-design.md`

## Intent

`shell_job_log` only returns the end of a log, at most 2000 lines or 1 MiB. An agent cannot find an error printed early in a long log, and while watching a job it re-reads the same lines on every call. The agent needs to search the whole log and to read only what is new.

## Goals

- Find matching lines anywhere in a job's log.
- Read only the lines written since the previous call, without skipping any.
- Existing calls keep their current lines and `truncated` value.

## Non-goals

- No dashboard change. Its log search keeps filtering the loaded tail.
- No regex, context lines, or multiple search terms.
- No new MCP tool, no REST query parameters, no streaming or waiting for new output.

## Approaches

- **A — Two optional parameters on `shell_job_log` (chosen).** No new tool to register, and the two parameters combine naturally. Cost: one tool has several read modes.
- **B — Separate `shell_job_search` tool.** Each tool is simpler, but it adds a tool to the catalog and makes "search only the new lines" awkward.
- **C — Line-number cursor.** Easier to read than a byte position, but every call must count lines from the start of the file, so it slows down as the log grows.

## Design

### Parameters

`shell_job_log(jobId, tail?, maxBytes?, contains?, sinceOffset?)`

- `contains`: case-insensitive literal substring (ordinal comparison). Null or empty means no filter. Not trimmed.
- `sinceOffset`: a byte position in the log, taken from an earlier `nextOffset`. `0` reads from the start.
- `tail` and `maxBytes` keep their clamps and defaults. `tail` is the maximum number of lines returned in every mode.

### Result

`ShellJobLogTail` gains `nextOffset` (64-bit integer). The REST log route returns the same record, so it gains the field too; its parameters do not change.

| `contains` | `sinceOffset` | Lines returned | `truncated` is true when | `nextOffset` |
|---|---|---|---|---|
| no | no | the last lines of the log (current behavior) | older lines were left out (current behavior) | end of the last complete line |
| yes | no | the **last** matches in the whole file | older matches were left out | end of the last complete line scanned |
| no | yes | the **first** lines after the offset | more lines remain to be read | just past the last line returned |
| yes | yes | the **first** matches after the offset | the scan stopped before the end | just past the last line consumed, matching or not |

Lines are always in file order. With `sinceOffset`, reading goes forward, so calling again with `nextOffset` until `truncated` is false visits every line once. A next match that does not fit is not consumed.

### Reading rules

- A line ends at `\n` or `\r`. Empty lines are dropped, as today.
- **Unfinished last line** (no line ending yet): with `sinceOffset` or `contains`, it is held back while the job is `Running` and not consumed; once the job has finished it is returned and consumed. The plain tail mode still shows it, as today, but leaves `nextOffset` before it, so a following incremental read returns it again, complete.
- **A line longer than `maxBytes`** in a forward or search read is cut to fit, never splitting a UTF-8 character, and consumed whole, so a cursor cannot get stuck. `contains` is tested against the whole line.
- Offsets count bytes in the file, including a byte order mark if there is one. The mark is not part of the first line's text.
- The scan reads the file in chunks and stops at the length it had when opened, so a fast writer cannot make a call run forever. Memory use does not grow with the log size, apart from a single very long line.
- As today, only the registry lookup runs under the cross-process lock; the log is opened with `FileShare.ReadWrite`.
- A missing log file returns no lines, `truncated: false`, and `nextOffset` equal to the given `sinceOffset`, or 0.

### Errors

- Negative `sinceOffset`, or one past the end of an existing log: `{ ok: false, code: "invalid_argument" }`. Job logs are never rotated, so such an offset belongs to another job or was made up.
- An offset inside a line is not detected; the rest of that line is returned.
- Unknown job: `not_found`, unchanged.

### Documentation

The tool description states both parameters and how to page with `nextOffset`. The server instructions sentence naming `shell_job_log (tail)` is updated to mention search and incremental reads.

## Shipped result (2026-12-01)

New files: `ShellJobLogReader.cs` (with a nested record for line windows), `ShellJobLogRead.cs`, and `ShellJobLogReaderTests.cs`. Changed: `ShellJobLogTail` gains `NextOffset`; `ShellJobStore.ReadTail` accepts the two optional arguments; `ShellJobTools.LogAsync` forwards them and returns `invalid_argument` for a bad offset; the tool catalog, tool description and server instructions were updated. No MCP tool or REST route was added; the REST tail response gains `nextOffset`, which the dashboard ignores.

Deviations from the design:

- The line-window record is nested inside the reader, and the result record lives in its own file, to satisfy `CodeOrganizationConventionTests`. The design left file layout to the builder.
- `ShellJobLogReader.Read` has an internal `FileStream` overload with a `beforeBackwardScan` hook, used by a regression test to truncate the log in the exact window where `EndOfLastCompleteLine` used to throw. The path-based signature is unchanged.
- The `tail` parameter description says "Maximum number of lines to return", because with `sinceOffset` it no longer means trailing lines.

Verification: 67/67 ShellJob plus code-organization tests passed. A full backend run had 1550/1551 pass; the one failure, in `PeerMemoryNotifyTests`, passed on a targeted retry and is unrelated. A live `shell_job_log` call through the running MCP host did **not** prove the new parameters: the host returned the same tail without `nextOffset` for both `contains` with no match and `sinceOffset: 0`, so it is still running the old binary. Reconnect or restart the host before relying on the new parameters in chat.

Deferred: a plain tail read can return `truncated: false` even when older lines were skipped by the byte window. This is pre-existing behavior that the design deliberately preserved, but an agent could wrongly believe it saw the whole log; use `contains` or `sinceOffset: 0` when completeness matters. Lines longer than `maxBytes` are cut without a visible flag; a larger `maxBytes` recovers them.
