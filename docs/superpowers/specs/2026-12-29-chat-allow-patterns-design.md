# Allow Patterns for Chat Command Approvals (design)

**Date:** 2026-12-29
**Status:** implemented
**Layers:** `Eling.Backend` (command reading, rule store, both chat engines, endpoints), `Eling.Desktop` (approval card, chat bar), `Eling.Backend.Tests`, `Eling.Desktop.Tests`
**Builds on:** `2026-12-25-desktop-agentic-chat-design.md`, `2026-12-25-claude-code-engine-and-settings-design.md`

## Problem

In `ask` mode a chat asks before a command runs. "Allow for this chat" matches one exact input: the
command and directory for `shell`, the whole input except `description` for Claude Code's `Bash`. It
lives in memory and ends with the chat or the backend process. `git status --short` and
`git status -uall` are therefore two questions, every new chat starts from zero, and the only way to
stop being asked is `auto`, which allows everything.

## Prior art

- `allow_session` (agentic chat design): exact match, per chat, in memory. It stays unchanged.
- Claude Code has its own allow rules in settings files. They cannot be used: the engine passes
  `--setting-sources ""`, because a settings file in a repository could run a hook or allow commands
  before Eling is asked.
- Claude Code does not ask for reads inside the workspace or for read-only shell commands. Those never
  reach Eling and no pattern applies to them.
- The dashboard has temporary auto-allow grants for database connections. They are per connection and
  expire, and are not reused here.

## Goals

- Allow a family of commands, such as `git status *`, from the approval card.
- Suggest the patterns from the command being asked about, so nothing has to be typed.
- Keep a saved pattern for later chats, in every workspace.
- List, add, edit and remove saved patterns, from a Settings sub-section on the desktop.

## Non-goals

- Patterns for tools other than command lines (files, database, memory, web).
- Deny patterns, expiring patterns, or lists per workspace.
- A dashboard UI: the dashboard has no chat.
- Judging what a program does with every argument.

## Anti-goals

- A command line that runs without asking although one of its commands was not covered.
- A suggestion that, accepted as it is, allows a command that changes or deletes something.
- A repository that can grant itself permission: rules are never read from the workspace.

## Constraints

- Both engines must behave the same. They share `AgentApprovalBroker`.
- The backend may run on another machine, so rules belong to the backend.
- Several Eling processes share the agent data folder.
- On Windows the `shell` tool runs `cmd`, which quotes differently from `sh`. Claude Code's `Bash` is a
  POSIX shell on every system.
- A newer desktop must work with an older backend and the reverse.
- Repository conventions: one type per file, multi-parameter records one parameter per line, no tuples,
  every catch logs.

## Approaches

**A. Saved per workspace on the backend.** Permission given in one repository does not reach another,
but the same question comes back in every repository. Rejected.

**B. One global list on the backend (chosen).** Fewest questions. Accepted cost: a pattern allowed for a
throwaway folder also applies to a repository that matters.

**C. Per chat, in memory.** No new storage and nothing left behind, but it does not solve the problem:
each new chat asks again. Rejected.

For matching, the alternative to reading the command line was to compare the raw text with a wildcard.
That is rejected outright: `git status *` would match `git status; rm -rf x`.

## Matching

### Pattern

One plain command of at most 500 characters, optionally ending in ` *`.

| Pattern | Command | Match |
|---|---|---|
| `git status *` | `git status` | yes |
| `git status *` | `git status --short` | yes |
| `git status *` | `git stash` | no |
| `git status` | `git status --short` | no |

Words are compared after quoting is removed, case sensitive. A pattern whose program is `*`, that holds
more than one command, or that cannot be read by the rules below is refused. `*` means something only at
the end.

### Reading a command line

The line is split on `;`, `&&`, `||`, `|` and new lines. It runs without asking only when **every** part
matches a saved pattern. A comment is ignored.

The whole line is asked, and no pattern is offered, when it holds:

| Construct | Why |
|---|---|
| `$`, backtick (also inside double quotes) | runs or inserts something not visible in the line |
| `(` `)` `{` `}` | subshells and groups |
| `<`, or `>` other than `2>&1`, `1>&2`, `>/dev/null` | reads or writes a file |
| single `&`, `\|&` | background work |
| `for`, `if`, `while`, `case`, ... at the start of a part | the real commands are inside |
| `NAME=value` before a command | can change which program runs |
| backslash before a new line, open quote, control character | cannot be read with certainty |
| on `cmd`: `'`, `%`, `^`, `!` | quoting and expansion differ from `sh` |

### Paths outside the workspace

A part is asked even when a pattern matches it, if any argument, or the value after `=` in an argument:

- starts with `~`,
- is an absolute path that is not inside the workspace,
- holds `..` as a path segment, or
- is a glob whose segment starts with `.` or `[` (`.*`, `[.][.]`), which the shell can expand to `..`.

On `cmd`, a switch is one letter (`/s`, `/d:x`); a longer `/Users` is a path.

This keeps `cat *` from reading keys in the home folder, and `cd *` from moving into another repository,
whose git configuration can run programs on `git status`. It is a text check: a link inside the
workspace that points outside is not detected.

### Not covered by patterns

- A `Bash` call with `dangerouslyDisableSandbox` is always asked.
- `auto` mode does not consult patterns.
- A command with an `--output` option (`git log --output=<file>`, `git show`, `git diff`) is always asked and gets
  no suggestion: it writes a file, and the text check cannot tell which.

## Suggestions

One suggestion per part that no saved pattern covers, without duplicates.

`*` is suggested **only** for programs known to read:

- `ls`, `cat`, `head`, `tail`, `wc`, `grep`, `pwd`, `stat`, `du`, `df`, `which`
- `git status`, `git diff`, `git log`, `git show`, `git blame`, `git ls-files`, `git rev-parse`
- `gh pr view`, `gh pr diff`, `gh issue view`, `gh run view`

Every other command is suggested exactly as written. An unlisted program therefore errs on the side of
asking. Programs that look read-only but can write or run something (`sort -o`, `tree -o`, `rg --pre`,
`find -delete`) are left off the list on purpose.

| Command | Suggestion |
|---|---|
| `ls -la query` | `ls *` |
| `git status --short` | `git status *` |
| `gh pr view 3` | `gh pr view *` |
| `git branch -D main` | `git branch -D main` |
| `pnpm run test` | `pnpm run test` |

The user can edit a suggestion or type a wider one (`git *`, `bash *`). That is their decision and is
not limited by the list.

## Storage

`agent-allow-rules.json` in the agent data folder, indented:

```json
{ "patterns": ["git status *", "ls *"] }
```

- One list for all workspaces. The check for paths outside the workspace still uses the chat's own workspace.
- Writes hold a lock file and replace the file through a temporary one.
- The file is read on every use, so a change from another process applies at once.
- A file that cannot be read allows nothing, is logged, and is never overwritten.

## Backend

`ToolApproval` gains the command line and its shell. Before asking, both engines check the saved
patterns, next to the existing `allow_session` check.

### Contract

The `approval` event gains:

| field | meaning |
|---|---|
| `suggestions` | patterns to offer, empty when none |
| `patternNote` | why none are offered for a command, else null |

`POST /api/agent/chats/{chatId}/approvals/{approvalId}` gains `patterns: string[]`.

| Result | When |
|---|---|
| 204 | saved and allowed |
| 400 | a pattern is invalid, the call is not a command, or the decision is not `allow` |
| 404 | the approval is unknown, answered, or of another chat |
| 500 | the file could not be written |

Anything but 204 saves nothing and leaves the approval waiting. After saving, every other waiting
approval that is now covered is allowed too, in any chat and workspace.

Routes for the saved list:

| Route | Body | Result |
|---|---|---|
| `GET /api/agent/allow-rules` | | 200 with the patterns, in the order the server sorts them (A-Z) |
| `POST /api/agent/allow-rules` | `{ "pattern": "..." }` | 204 saved; 400 with the reason when the pattern is invalid; 500 when not saved |
| `PUT /api/agent/allow-rules?pattern=<old>` | `{ "pattern": "<new>" }` | 204 replaced; 400 when the new pattern is invalid, and the old one stays; 404 when the old one is not saved; 500 when not saved |
| `DELETE /api/agent/allow-rules?pattern=` | | 204 removed; 500 when not saved |

A replacement is one write of the file under the store's lock, and the new pattern is checked before the
file is touched. A file that cannot be read is never overwritten. After a POST or a PUT that saved, waiting
approvals that the list now covers are allowed, as after a save from a card.

The log gets the number of patterns saved and the result, never the command or the pattern text.

## Desktop

```
Approval  Bash
Runs a command with your user account.
Command:  git status --short; git diff --stat; pnpm run test

Always allow (all workspaces)
  [x] git status *
  [x] git diff *
  [ ] pnpm run test
[Allow and save patterns]

[Allow]  [Allow for this chat]  [Deny]  [Note with a denial]
```

- Suggestions ending in `*` start ticked; exact ones do not. Each text can be edited.
- With nothing ticked, "Allow and save patterns" shows "Select at least one pattern" and sends nothing.
- A refused save shows the reason on the card, which stays answerable.
- After saving, the card reads "Allowed, patterns saved". Cards released by it read "Allowed".
- A `Rules` button beside `Ask` / `Auto` opens the saved patterns, each with `Remove`,
  and says when there are none or they cannot be loaded.
- With an older backend there are no suggestions, and the card looks as it does today.

### Settings: Allow patterns

A sub-section of the desktop Settings page, after Approvals, laid out like the others. It is not in the
sidebar and not in the dashboard.

- Lists the saved patterns in the server's order. Each row has `Edit` and `Remove`; `Edit` turns the row into a
  text box with `Save` and `Cancel`.
- An add field with `Add pattern` sits below the list. A refused pattern shows the backend's reason beside the
  field, and the text stays.
- A refused replacement shows the reason on its row, which stays in edit mode with the text kept.
- A short hint says that `*` only at the end allows any further arguments, and that the patterns apply to every workspace.
- States said plainly: no patterns yet; the list could not be loaded; the backend predates allow patterns, so
  nothing can be changed here (the add field and the edit buttons are hidden); and the instance is not connected.
- The `Rules` button in Chat shows the same list. It reloads each time it opens, so a change made in Settings
  shows there. Chat keeps only `Remove` there.

## Security

| Risk | Handling |
|---|---|
| Compound command hides a second one | every part must match |
| Expansion hides a command | the line is asked |
| Wide suggestion accepted without reading | `*` only for listed read commands |
| Reading secrets through `cat *` | paths outside the workspace are asked |
| Repository grants itself permission | rules live in the agent data folder |

Accepted limits, to be stated to the user:

- A saved pattern applies to every workspace.
- `git diff *` also runs configured diff programs (`--ext-diff`, `diff.<driver>` settings).
- A wildcard such as `ls *` expands after the check, so a file in the workspace whose name looks like an option
  (`--output=x`) reaches the command as one.
- A link inside the workspace can point outside.
- A saved pattern appears in the backend log only, not in the audit trail.
- Any client that can reach the backend can add or remove rules, as it can already answer approvals.

## Testing

Backend:

1. Reading: splitting, quoting, every construct in the table above, `cmd` quoting.
2. Matching: prefix and exact, refused patterns.
3. Paths outside the workspace are asked: `~`, absolute, `..`, `--file=../x`.
4. Suggestions: each one is a valid pattern that matches its own command; unlisted programs are exact.
5. Store: one global list, unreadable file, remove.
6. Broker: saving releases covered approvals of every workspace; an invalid pattern releases none.
7. One turn with a stub provider: the event carries suggestions, and the next matching call is not asked.

Desktop: selected and edited patterns are sent; nothing ticked sends nothing; a refused save.

## Verification

Build both projects and run both suites. Then run the desktop against a backend with a fake provider and
look at the card and the `Rules` list in screenshots, including a narrow window.

## Decisions to check

Made by the author and accepted in review.

1. `*` is suggested only for listed read commands.
2. Paths outside the workspace are always asked, even when a pattern matches.
3. Exact suggestions start unticked.

## What is left to the builder

File split, wording of the notes, and the layout of the rows within the existing card.
