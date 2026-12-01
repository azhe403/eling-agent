# Options for Ambiguous Command Requests — Design

- **Date:** 2026-12-01
- **Status:** Shipped (2026-12-01)
- **Size:** Small

## Intent

When a request could reasonably mean several different shell actions, an agent may pick one on its own and run the wrong thing. Eling should instruct the connected agent to work out the possible actions first and let the user choose before anything runs.

## Goals

- An ambiguous request leads to a short choice, not a guess.
- Clear requests run as they do today, with no menu.
- The rule reaches every connected MCP client through the server instructions.

## Non-goals

- No new MCP tool, REST endpoint, or dashboard UI.
- No change to how the shell tools work or to their security rules.
- No server-side ambiguity detection or enforcement.
- Not delivered as a memory or a skill.

## Approaches

- **A — Server instructions (chosen).** Added to the string array in `ServerInstructions.cs`, which clients receive at initialize. It depends on the agent following it.
- **B — Memory or skill.** Rejected by the user: it applies only when recalled or loaded.
- **C — Enforcement in the shell tools.** The server sees only the command, not the request that led to it, so it cannot judge ambiguity.

## Design

The instruction states these rules:

- **Trigger:** only when the user's request is ambiguous and several shell actions are reasonable. Running a shell command is not a trigger by itself. A clear request gets no menu.
- **Options:** first find the possible actions, then offer 2–5 concrete, mutually exclusive ones. Each has a short description of what it does and why. Recommend one.
- **Asking:** use the host's native question or choice tool (such as `question`) when available; otherwise ask in plain text.
- **Before the answer:** run nothing for the ambiguous request, whether through `shell_execute`, `shell_job_start`, or a host shell.
- **After the answer:** execute exactly the chosen option. If it is refused or fails, report that; do not switch to another action without asking.
- **Security:** options are held to the same boundaries as `shell_execute` and `shell_job_start`. Never offer a command that would be refused, including a guardrail violation, a blocked command, or a working-directory escape.

Existing instructions that are more specific, such as the closed `eling update` menu, keep their own choices.

### Verification

- Tests in `tests/Eling.Backend.Tests/MemoryToolsTests.cs`, near the other server instruction assertions, assert that the new text is present in `ServerInstructions.Default`. They cover the text, not agent behavior.
- Hosts cache server instructions from the initialize handshake. Reconnect or restart an already-connected host before checking the change there. This is not a code defect.

## Shipped result (2026-12-01)

One new `Sections` entry, `Ambiguous command requests:`, placed after the long-running commands entry, with assertions in `MemoryToolsTests`. No deviation from the design. The targeted tests passed 3/3 and review found no Critical or Important issues.

Open minors: the entry does not name `shell_disabled` among the refusals; several rules are not pinned by an assertion; the placement test only proves the entry comes before `Eling update:`. Agent behavior was not verified live, and a connected host needs a reconnect to receive the new text.

## Left to the builder

- Exact wording, and whether it is a new array entry or part of the existing shell text, including its position.
- Which phrases the tests assert.
