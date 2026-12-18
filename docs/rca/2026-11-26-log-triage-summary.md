# Log triage summary

Rolling summary of ERROR/WARN triage of the backend logs with the Eling log tools. Latest pass: **2026-12-18, active file up to about 16:19 UTC+7**: **6 ERROR / 270 WARN / 0 FATAL**. Full day 2026-12-17 (archived file): **2 ERROR / 120 WARN / 0 FATAL**.

**Counting method:** counts use a literal filter on the `Level` and `MessageTemplate` fields (`filteredTotal`). Log lines can be concatenated, and the tool then counts a match on each line, so treat totals as approximate. The tool's `level` filter also matches other records, so do not mix it with literal filters. Apostrophes in templates are JSON-escaped (`\u0027`), so a filter containing `'` can miss records - filter on a prefix without it. The active log is still being written; counts move between reads. Identifiers are redacted.

## Top 5 (2026-12-18, to ~16:19)

| # | Issue family | 12-18 | 12-17 full | RCA |
|---|--------------|-------|------------|-----|
| 1 | `Shell job supervisor could not read the registry` (lock contention) | **41 WARN** (+1 ERROR in `shell_job_wait`) | 6 | [shell registry lock](2026-12-17-shell-job-registry-lock.md) (**new**) |
| 2 | `Docs watcher error in {Root}` | **21 WARN** | 8 | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 3 | `{Tool} failed` (EditFile) | **14 WARN** | 28 | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 4 | `Skipping skill folder` | **8 WARN** | 37 | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 5 | MCP `subscriptions/listen` request handler cancelled | **8 WARN** | 6 | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md) |

Also on 12-18: dashboard owner lease 10, Apiker reimport 6, codebase watcher overflow 4, audit flush failed 4, `Failed to read codebase status` 1 ERROR, `Codebase watcher batch index failed` 1 ERROR. Long tail ~150 of many small templates. **0 on 12-18:** `Could not enumerate`, `Skill folder vanished`, `Database unavailable`, `Unhandled exception` (other than the shell_job_wait one), `HTTP host crashed`, `Peer promotion timeout`, `Hosting failed to start`.

## Top 5 (2026-12-17, full day)

| # | Issue family | Count | RCA |
|---|--------------|-------|-----|
| 1 | `Skipping skill folder` | **37 WARN** | [skill catalog](2026-11-28-skill-catalog-scan-disk-io.md) |
| 2 | `{Tool} failed` (EditFile) | **28 WARN** | [tool failed](2026-12-13-tool-failed-file-contention.md) |
| 3 | `Docs watcher error in {Root}` | **8 WARN** | [docs watcher](2026-11-25-docs-watcher-buffer-overflow.md) |
| 4 | MCP cancel / `Shell job supervisor` (tie) | **6 / 6 WARN** | [MCP cancel](2026-11-28-mcp-request-handler-cancel.md), [shell registry lock](2026-12-17-shell-job-registry-lock.md) |
| 5 | Apiker reimport failed | **3 WARN** | [Apiker reimport](2026-12-01-apiker-reimport-http-418.md) |

The **2 ERROR** records on 12-17 are `Codebase watcher batch index failed` with `FileNotFoundException` on a temp file in the frontend tree (a file deleted mid-scan) - same watcher family as [codebase index locked](2026-12-11-codebase-index-database-locked.md), different exception.

## What changed since the 2026-12-17 pass

- **ERROR volume fell from 130 (12-16) to 2 (12-17) and 6 (12-18)**: the web-push crash loop is gone (0 both days), and the codebase-index family is now sparse.
- **A new lock-contention family appeared**: the machine-global shell-job registry lock (41 supervisor WARNs on 12-18, plus one unhandled `shell_job_wait` ERROR). New RCA.
- **Docs watcher, EditFile and the skill catalog remain the steady background trio**, in the low tens per day.
- `Could not enumerate` and `Skill folder vanished` are 0 on both days.

## Notes

- Git: `git fetch --all --prune` succeeded; local `main` is 89 ahead of `origin/main` and 0 behind, so no pull was needed.
- No production code was changed by this triage. One new RCA was created (shell-job registry lock); the docs-watcher, skill-catalog, Apiker, MCP, tool-failed, codebase-index and web-push RCAs were updated in place.
