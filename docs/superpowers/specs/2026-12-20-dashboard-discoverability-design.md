# Design: Dashboard discoverability for new users

**Date:** 2026-12-20
**Status:** Phase 1 recall side implemented (2026-12-20); approval-message URL, Phase 2 and Phase 3 open.
**Scope:** `ServerInstructions`, `recall` response DTO, approval-required tool results, installer output, backend startup log, CLI help, desktop app menu, `README.md`. No dashboard UI changes.

## Intent

Most users never learn that Eling ships a web dashboard, although the same backend binary already serves it at `http://127.0.0.1:4317` (staging/global) or `http://127.0.0.1:4417` (dev, `ELING_DASHBOARD_PORT`). The URL appears only in `INSTALL.md` and `docs/using-eling.md`; `README.md` mentions the dashboard without a URL, and nothing in the agent-facing flow (MCP instructions, recall, approval messages) points to it. When a tool waits for dashboard approval, or a user wants to browse memories or logs, there is no obvious next step.

## Goals / non-goals

- Goal: surface the dashboard URL at the moments it matters - approval-required results, the first recall of a session, installer output - not as a one-time announcement.
- Goal: give agents the knowledge to answer "where do I see memories / logs / approvals?".
- Goal: resolve the URL from the active configuration (`DashboardPort.Resolve()`, `ELING_DASHBOARD_PORT`), never hardcode 4317.
- Non-goal: new dashboard features, analytics, or auto-opening a browser by default.
- Non-goal: changing port ownership or the lease mechanics.

## Approaches considered

1. Agent-mediated hints (picked, phase 1): one line in the MCP server instructions, the URL in `recall`, and the URL in every approval-required result. Highest reach because most users interact through an agent; no UI work.
2. Install/startup announcement (phase 2): last line of the installer output and one backend startup log line. Reaches the first touch, but it is one-time and easy to ignore.
3. Surface entry points (phase 3): a CLI subcommand to open the dashboard, a desktop app menu item, the URL in the README quick start. Reliable inside each surface, but narrower.

## Design

Phase 1 (P0) - agent-mediated:

- `ServerInstructions`: one line naming the dashboard and its URL, with the port resolved at call time.
- `recall` response: carry the dashboard URL (e.g. `dashboardUrl`) so the agent can mention it when relevant; the exact field shape is left to the builder.
- `recall` response: a new `recallAt` field - one ISO-8601 timestamp with the machine's local UTC offset, on every call - so the agent always knows the current date and time (user decision, 2026-12-20).
- First-conversation introduction (user decision, 2026-12-20): recall carries an introduction hint - "Eling has a web dashboard at http://127.0.0.1:{port} - memories, logs, approvals, settings" - alongside `recallAt`, and `ServerInstructions` tells the agent to relay it once, naturally, in its first reply of the conversation, and again only when a later recall's `recallAt` falls on a different local date than the one it last mentioned (a conversation that spans midnight re-introduces it on the new day). There is no server-side first-recall detection: the agent is stateless per conversation, so it already knows whether this is its first recall in this chat; the hint rides on every recall and the agent dedupes it against its own context. Scope for now: this introduction only; tracking whether the dashboard was actually opened since Eling started is parked.
- Approval-required tool results (`db_*` writes, `redis_*` mutations, and any tool gated by a dashboard approval): the message includes the URL (`Approve in the Eling dashboard: http://127.0.0.1:{port}`), not just "needs dashboard approval".

Phase 2 (P1) - first touch:

- Installer: final line with the dashboard URL.
- Backend startup: log `Dashboard: http://127.0.0.1:{port}` when the process owns the HTTP port.

Phase 3 (P2) - entry points:

- CLI: a subcommand that opens the dashboard in the default browser, plus the URL in `--help`.
- Desktop app: an "Open dashboard" menu/tray item.
- `README.md`: the URL next to the existing "web dashboard" mention.

Edge cases:

- Several instances: staging (4317) and dev (4417) can run at once. Each process advertises its own resolved port; an MCP-only instance that lost the port race still advertises the configured port because the peer serves the dashboard there.
- Advertise `http://127.0.0.1:{port}` for determinism; `localhost` works too (Kestrel binds `127.0.0.1` and `::1`).
- The desktop app "Backend URL" settings are out of scope.

## Testing

- Unit test for URL composition from a configured port (4317 and 4417).
- Approval-message test: the result contains the resolved URL.
- `recall` DTO test: the field is present, uses the configured port, and `recallAt` is a valid ISO-8601 timestamp carrying the machine's local offset.
- `ServerInstructions` contract test: the once-per-conversation and re-mention-on-a-new-day rules are present.

## Success criteria

A new user who hits an approval, or asks where to see memories or logs, gets the dashboard URL without reading any docs.

## Left to the builder

- Exact DTO field name and whether `recall` carries it on every call or once per session.
- Exact shape of `recallAt`: recommended one ISO-8601 string with the local offset (e.g. `2026-12-20T20:45:12+07:00`), not split date/time fields.
- Whether the hint rides on every recall response or is gated by a cheap process/day marker; the once-per-conversation (and again on a new day) rule is enforced by the agent's instructions, not by server state (MCP stdio carries no chat identity).
- Parked - detecting whether the dashboard was already opened: the audit trail cannot answer it reliably. No global HTTP GET audit middleware exists (only per-endpoint hooks record `Actor = dashboard`, e.g. DatabaseEndpoints and CodebaseEndpoints), static assets and the audit read API are excluded by design, raw access entries expire after 14 days (rollups carry no exact timestamps), and the desktop app shares the same actor. The reliable route is a visit marker written on dashboard page load and persisted on disk (never in-memory state), or the audited GET middleware the audit design already specifies.
- Whether the installer knows the configured port at install time (fallback: the default port).
- Desktop: open the dashboard in the external browser or embed it.
