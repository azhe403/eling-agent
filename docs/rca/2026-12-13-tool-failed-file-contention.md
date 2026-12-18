# RCA: MCP Tool Calls Fail on File Contention and Stale Edits

**Period:** 2026-12-13 (first full day observed) → 2026-12-14 (ongoing)
**Severity:** Low–Medium — the caller loses an edit and must retry; no data corruption observed
**Status:** Open
**Scope:** Shared log; every backend process serving MCP file tools in this checkout. Paths reduced to workspace-relative form.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and absolute local paths are redacted. Evidence uses tool names, relative paths, process IDs and exception text only.

---

## Summary

```
{Tool} failed
   at Eling.Backend.Mcp.Tools.FileSystemTools.Execute(...)
```

`SourceContext = Eling.Backend.Mcp.Tools.FileSystemTools`, `Tool = EditFile`.

| Log day | Count |
|---------|-------|
| 2026-12-13, full day | **54** |
| 2026-12-14, to ~16:28 | **7** (not recounted for the full day) |
| 2026-12-15, to ~16:29 | **31** |
| 2026-12-15, full day | **61** |
| 2026-12-16, to ~16:29 | **16** |
| 2026-12-16, full day | **38** |
| 2026-12-17, to ~16:32 | **15** |
| 2026-12-17, full day | **28** |
| 2026-12-18, to ~16:19 | **14** |

## Two shapes

1. **A stale edit (caller error).** `Eling.Core.Exceptions.OldStringNotFoundException: Old string was not found in '<path>'` from `FileSystemService.EditFile`. The caller passed an `oldString` that no longer matches the file. The tool is behaving correctly; the fix is on the caller side (re-read before editing).
2. **A locked file (contention).** `System.IO.IOException: The process cannot access the file '<path>' because it is being used by another process` from `File.WriteAllText` inside `EditFile`. This happens when another process holds the file: a `dotnet watch` build, another MCP session editing the same file, or an indexer reading it. This is the shape that points at a real gap: the write path has no bounded retry, unlike the lease and cache stores in this repo, so an edit that loses the race simply fails.

## Root cause

For shape 2, the shared checkout and the running dev servers mean the same source file is read and written by several processes at once; `File.WriteAllText` opens with an exclusive share mode and gives up immediately on the first sharing violation. Without a retry, a transient lock becomes a lost edit. Which process held the file in the sampled record is not recorded, so the holder is not identifiable from the log.

## Impact

- One failed tool call per record; the caller must retry (and a retry of shape 1 fails again until it re-reads).
- No partial write was observed: the failure happens before any bytes are written.

## Resolution

1. Retry the write in `EditFile` a few times with short backoff on `IOException` / `UnauthorizedAccessException`, as `DashboardOwnerLeaseStore` already does for its file.
2. Open with `FileShare.Read` where the write does not need exclusivity, so a concurrent reader does not block it.
3. For shape 1, keep the clear error; it is a caller contract, not a tool defect.

No code was changed during this triage.

## Prevention

- A test that holds a read handle on a file and asserts `EditFile` still completes (after retry), plus one that asserts a stale `oldString` reports `OldStringNotFoundException` without writing.

## Related Issues

- `2026-12-11-codebase-index-database-locked.md` — the same shared-checkout contention shape, on SQLite instead of a text file.
