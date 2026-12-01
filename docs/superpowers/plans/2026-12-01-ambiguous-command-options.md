# Options for Ambiguous Command Requests Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tell every connected MCP client to offer options and wait for a choice when a command request is ambiguous.

**Architecture:** Add one new entry to the `Sections` array in `ServerInstructions.cs`; `Default` joins the array, and clients receive it at initialize. The change is instruction text only, pinned by assertions in the existing server instruction test.

**Tech Stack:** C# / .NET, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-01-ambiguous-command-options-design.md`

## Global Constraints

- Change only these two files: `src/backend/Eling.Backend/Mcp/ServerInstructions.cs` and `tests/Eling.Backend.Tests/MemoryToolsTests.cs`. The one exception is ticking the checkboxes in this plan as steps finish.
- No commit. The checkout holds other uncommitted work, including earlier edits to `ServerInstructions.cs`. Keep them as they are.
- No git index operations (no add, restore, stash, reset, or similar).
- Do not stop the dev servers.
- No new MCP tool, REST endpoint, or dashboard UI. No change to the shell tools or their security rules. No server-side ambiguity detection. No memory or skill.
- Copy the instruction string and the test code exactly as written below.
- Run all commands from the repository root in PowerShell.

## Review Focus

The tests check the text only, not agent behavior. Check these when reviewing the wording and the diff:

- A clear command request: it runs with no menu.
- An ambiguous request: nothing runs before the answer, including through a host shell.
- The chosen option is refused or fails: the agent reports it and asks before doing anything else.
- `eling update`: its closed three-choice menu is unchanged.
- Placement: the new entry sits directly after the `Long-running commands use` entry. The test only proves that it comes before `Eling update:`.

---

### Task 1: Add the ambiguous command requests instruction

**Files:**
- Modify: `src/backend/Eling.Backend/Mcp/ServerInstructions.cs` (the `Sections` array)
- Test: `tests/Eling.Backend.Tests/MemoryToolsTests.cs` (method `AddElingMcpServer_ConfiguresCanonicalSourceInstructions`)

**Interfaces:**
- Consumes: `ServerInstructions.Sections` (`string[]`).
- Produces: one more array entry, starting with `Ambiguous command requests:`. No signature changes.

- [x] **Step 1: Write the failing test**

In `AddElingMcpServer_ConfiguresCanonicalSourceInstructions`, insert this after the last line, `Assert.Contains("file_edit", options.ServerInstructions, StringComparison.OrdinalIgnoreCase);`, and before the method's closing brace:

```csharp
        Assert.Contains("Ambiguous command requests:", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("first identify the possible actions", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("2-5 concrete, mutually exclusive options", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("recommend one", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("`question`", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Run nothing for that request", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("execute exactly the chosen option", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("do not switch to another action without asking", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("Clear requests need no menu", options.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("never offer a guardrail violation", options.ServerInstructions, StringComparison.Ordinal);
        Assert.True(
            options.ServerInstructions.IndexOf("Ambiguous command requests:", StringComparison.Ordinal)
                < options.ServerInstructions.IndexOf("Eling update:", StringComparison.Ordinal));
```

- [x] **Step 2: Run the targeted tests and verify they fail**

```powershell
$env:ELING_OUTPUT_ROOT=".bin-test"; dotnet test tests/Eling.Backend.Tests --artifacts-path .bin-test --filter "FullyQualifiedName~AddElingMcpServer_ConfiguresCanonicalSourceInstructions|FullyQualifiedName~DocsInstructionTests"
```

Expected: FAIL in `AddElingMcpServer_ConfiguresCanonicalSourceInstructions` because `Ambiguous command requests:` is not in the instructions. A build error or any other failure is not the expected result: stop and report it.

- [x] **Step 3: Add the instruction entry**

In `ServerInstructions.cs`, add this as a new entry immediately after the entry starting `"Long-running commands use` and immediately before the entry starting `"Eling update:`. Use the same 8-space indentation, and leave one blank line before and after it, like the other entries:

```csharp
        "Ambiguous command requests: when a user's request could reasonably mean several different shell actions, first identify the possible actions, then offer 2-5 concrete, mutually exclusive options with a short description of what each does and why, and recommend one. Use the host's native question or choice tool (`question`) when available; otherwise ask in plain text. Run nothing for that request - through `shell_execute`, `shell_job_start`, or a host shell - until the user chooses, then execute exactly the chosen option. If it is refused or fails, report that and do not switch to another action without asking. Clear requests need no menu; already-specific choice flows such as `eling update` keep their own options. Options must respect the same boundaries as `shell_execute` and `shell_job_start`: never offer a guardrail violation, a blocked command, or a working-directory escape.",
```

- [x] **Step 4: Run the targeted tests and verify they pass**

Run the command from Step 2 again.

Expected: PASS, 0 failed.

- [x] **Step 5: Run the full backend suite once**

```powershell
$env:ELING_OUTPUT_ROOT=".bin-test"; dotnet test tests/Eling.Backend.Tests --artifacts-path .bin-test
```

Expected: PASS, 0 failed. If a test unrelated to this change fails and looks flaky, rerun only that test once, replacing `<TestName>` with its name:

```powershell
$env:ELING_OUTPUT_ROOT=".bin-test"; dotnet test tests/Eling.Backend.Tests --artifacts-path .bin-test --filter "FullyQualifiedName~<TestName>"
```

Report both results. Do not fix the unrelated test.

- [x] **Step 6: Report without committing**

Report the test results and confirm that only the two files were edited by this task. Do not commit.

State that the instructions were not verified live: hosts cache server instructions from `initialize`, so a host must reconnect or restart before the new text is visible in chat. Do not claim live verification from the current session.
