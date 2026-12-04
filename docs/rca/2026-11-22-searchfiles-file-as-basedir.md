# RCA: SearchFiles Given a File Path as basePath

**Date:** 2026-11-22 (first observed) → 2026-11-30
**Severity:** Low — single tool call failed
**Status:** Open; rare recurrence
**Scope:** This workspace (Development). No client-workspace identifiers recorded.

**Identifier policy:** local filesystem paths and client identifiers are redacted; evidence uses the tool name, relative path shape and correlation ID only.

---

## Summary

The MCP tool wrapper logged:

```
{Tool} failed
Eling.Core.Exceptions.NotADirectoryException: Path '<workspace>/docs/superpowers/plans/<file>.md' is not a directory.
   at Eling.Backend.FileSystem.FileSystemService.SearchFiles(...)
   at Eling.Backend.Mcp.Tools.FileSystemTools.<>c__DisplayClass21_0.<SearchFiles>b__0()
```

`Tool = SearchFiles`, `CorrelationId = mcp-a9673e43f4e7`, `AspNetEnvironment = Development`, `ProjectId` = this workspace.

## Evidence

- `backend.jsonl`, literal `contains = "is not a directory"` → one WARN at 09:06 UTC+7 on 2026-11-30; an earlier single occurrence was recorded on 2026-11-22.
- The failing path is a Markdown spec/plan file under `docs/superpowers/plans/`, not a directory. Local path details are redacted.
- No related ERROR or repeated attempts in the same window.

## Root cause

The caller passed a concrete file path as `basePath` to a directory-oriented search tool. `FileSystemService.SearchFiles` requires a directory and throws `NotADirectoryException`; the tool wrapper logs the exception at WARN and returns a failure to the agent. This is tool-input misuse rather than a filesystem fault.

## Impact

- One search tool call failed; the agent could retry with a directory path.
- No confirmed user-facing effect.

## Resolution

1. Validate `basePath` in `SearchFiles`: if it is an existing file, either search that single file or return a clear `InvalidArgumentException` naming the expected directory.
2. Do not log an expected validation failure at WARN; return it in the tool result and log at DEBUG.
3. Add a test with a file path as `basePath` asserting the chosen behavior.

## Prevention

- Document in the tool description that `basePath` must be a directory.
- Keep the existing correlation ID so a failed call can be traced to its agent request.

## Related Issues

- None known; other 2026-11-30 signatures are unrelated.
