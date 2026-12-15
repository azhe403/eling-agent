# Dashboard → Desktop Parity Backlog

- **Date:** 2026-12-10
- **Direction:** dashboard is the reference (it develops faster), desktop catches up.
- **Source:** parity audit of `src/frontend/Eling.Dashboard` vs `src/desktop/Eling.Desktop`.
- **Roadmap:** a weekly scheduled audit ("Weekly Dashboard-Desktop Parity Audit", Saturdays 07:00) refreshes the gap list.

## Slice order and status

Behavior drift on pages that already exist on both sides first, then missing pages by value-for-a-desktop-client vs cost.

| # | Feature | Gap kind | Size | Status |
|---|---------|----------|------|--------|
| 1 | Memories: scope/type/tier/global persisted | missing | S | done (search deliberately not restored) |
| 2 | Memories: copy ID, non-Active badge, filter-aware empty state | missing/partial | S | done |
| 3 | Memories: paging, create-into-any-runtime, chip tag editing, SSE topic filtering | partial/divergent | S/M | done 2026-12-13 |
| 4 | Workspaces: sort (6 keys + direction) + persistence | missing | M | done |
| 5 | Workspaces: live CPU/RAM poll (10 s, only while visible) | partial | S | done |
| 6 | Workspaces: delete dialog running-instance warning + disabled confirm | partial | S | done |
| 7 | Workspaces: grouped tree dead state | divergent | S | removed (no group toggle in the view) |
| 8 | Settings: log-format card; provider config split toward a Judge surface | missing/divergent | M | log-format card done 2026-12-13; provider-config split pending |
| 9 | Approvals page | missing | M | done 2026-12-13 |
| 10 | Tools page (per-tool / per-group toggles) | missing | M | done 2026-12-13 (jump-to chips omitted) |
| 11 | Commit Lease page | missing | M | todo |
| 12 | Judge page | missing | M | todo |
| 13 | Logs page (read-only first) | missing | M | todo |
| 14 | Skills (read-only first, then mutations) | missing | M/L | todo |
| 15 | Docs (read-only first, then mutations) | missing | M/L | todo |
| 16 | Audit Trail | missing | M | done 2026-12-15 |
| 17 | Home (aggregator) | missing | M | todo |
| 18 | Codebase search + file viewer | missing | L | in progress - phases 1-2 done 2026-12-13 (tabs, limit, persistence, rebuild re-attach); polish pending |
| 19 | Shell config, then Shell Jobs | missing | M/L | todo |
| 20 | Databases, Apiker | missing | XL | todo |

## Standing notes

- Desktop stays native Avalonia - no web view (user decision).
- In this shared checkout: no worktrees, commit only own files with a commit lease.
- Deliberate deviations are recorded where they happen; e.g. the memories search text is not restored across restarts because a stale query silently hides memories.
