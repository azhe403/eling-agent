# RCA: Ignore-File Discovery Fails on Unopenable Directories

**Period:** 2026-12-10 (first full day observed) → 2026-12-12 (ongoing)
**Severity:** Low–Medium — indexing still works, but nested ignore rules in the affected subtree are unseen and the log is flooded
**Status:** Open
**Scope:** Shared log; the codebase indexer of this workspace. Directory and file names below are reduced to relative paths; the workspace root itself is redacted.

**Identifier policy:** hosts, IPs, ports, usernames, client workspace names and absolute local paths are redacted. Evidence uses relative paths, process IDs, method names and exception text only.

---

## Summary

```
Could not enumerate {Dir} while looking for ignore files.
System.IO.DirectoryNotFoundException: Could not find a part of the path '...\sub'
   at Eling.Core.Codebase.GitignoreFilter.DiscoverIgnoreFiles(...)
```

`SourceContext = Eling.Core.Codebase.CodebaseIndexService`.

| Log day | Count |
|---------|-------|
| 2026-12-10, full day | **2,030** |
| 2026-12-11, to ~16:20 | **~1,394** |
| 2026-12-11, full day | **3,364** |
| 2026-12-12, to ~16:36 | **883** |
| 2026-12-12, full day | **986** |
| 2026-12-13, to ~17:28 | **0** (the processes in that window stopped logging it, consistent with a build carrying the fix; not separately verified) |

This single template is ~90% of all WARN volume on 2026-12-10 and ~64% on 2026-12-11.

## Root cause (confirmed from code, `GitignoreFilter.cs:140-171` and `CodebaseIndexService.cs:11`)

1. `DiscoverIgnoreFiles` walks the whole workspace tree breadth-first to find every `.gitignore`, skipping only `SkipDirs` (`.git`, `.eling`, `.agents`, `bin`, `obj`, `node_modules`, `.next`, `dist`, `build`, `out`, `.turbo`, `.vercel`, `.artifacts`, `.bin-opencode`, `.opencode`, `.openchamber`). The local build-output folders `.bin-test*` / `.bin-dev*` / `.bin-hook*` are **not** in that set, so the walk descends into them.
2. On Windows a directory name with a **trailing space** cannot be opened through the Win32 API (the trailing space is stripped), so `Directory.GetDirectories` / `GetFiles` throws `DirectoryNotFoundException` for that directory and every child the parent listed. The workspace contains both a trailing-space build-output folder and its non-space twin, which makes this deterministic, not transient.
3. The failure is caught per directory and logged at WARN with the full path, then discovery continues. `GitignoreFilter.Load` runs this walk on every index load, so the same unopenable subtree produces the same WARNs on every pass, from every backend process.

Effect beyond noise: nested `.gitignore` files inside the unopenable subtree are never seen, so their exclusions silently stop applying. In practice the affected subtree is build output, so the practical indexing impact is small; the log flood is the real problem.

## Impact

- ~2,000 identical WARN records per day, dwarfing every other family and hiding real signals.
- Repeated full-tree walks into build-output folders on every load, wasting I/O.

## Resolution

1. Add the `.bin*` build-output family (and any other local artifact roots) to `SkipDirs`, the same way `.bin-opencode` and `.artifacts` are already skipped.
2. Trim trailing spaces/dots from directory names before opening, or skip names that are not openable without logging at WARN.
3. Demote this per-directory failure to DEBUG (or rate-limit via `RepeatLogLimiter`), keeping one WARN per root.
4. Delete the stray trailing-space folder in the workspace root; it is not needed.

## Fix applied (2026-12-11, code first, then tests)

1. **Local build-output folders are skipped.** `CodebaseIndexService.IsSkippedPath` now also treats any segment starting with `.bin` (case-insensitive) as skipped, in addition to the exact `SkipDirs` entries. That covers `.bin`, `.bin-dev-a`, `.bin-test-manual`, the trailing-space twin, and their children, so discovery never descends into them.
2. **Enumeration failures are DEBUG.** A directory that cannot be opened (deleted mid-walk, trailing-space name) is a per-directory detail, not a warning worth repeating on every load.

Tests (written after the code, per the workspace rule): `IsSkippedPath_LocalBuildOutputFoldersAreSkipped` (7 cases) and `GitignoreFilter_TrailingSpaceBuildFolder_DoesNotWarn` in `CodebaseWorkspaceRootTests` - 36/36 in that class; `Eling.Core.Tests` **1362/1362**.

Not done: deleting the stray trailing-space folder from the workspace root (it is untracked local clutter, left for the owner).

## Prevention

- A test: a directory whose name ends with a space (created via a verbatim path) must not fail discovery or warn.

## Related Issues

- The docs-watcher overflow RCA (`2026-11-25-docs-watcher-buffer-overflow.md`) — same "watch the whole tree including build output" shape, different watcher.
