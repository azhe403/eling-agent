# Notification Center (Dashboard + Desktop) — Design

- **Date:** 2026-12-14
- **Status:** Approved (2026-12-14)
- **Scope:** `src/backend` (`Eling.Core`, `Eling.Backend`), `src/frontend/Eling.Dashboard`, `src/desktop/Eling.Desktop`, tests
- **Context:** builds on the existing SSE topic stream (`docs/superpowers/plans/2026-08-28-realtime-dashboard-memory-sse.md`) without changing its contract.

## Intent

Eling already pushes change signals to the dashboard and the desktop shell, but a person has no single place to see *what happened and what needs attention*: approval requests wait on their own page, a held commit lease is invisible until a commit fails, and an available update is only a log line. This design adds one durable notification feed, pushed live to both surfaces, with history and read state. Dashboard display is opt-in for the person using the web UI.

## Goals

- One notification feed shared by every process on the machine (same machine-scoped model as the commit lease).
- Live push over SSE to the dashboard and to the Avalonia desktop app.
- History survives reconnect and restart; read state is shared across surfaces (reading it in the dashboard also clears the desktop badge).
- Every activity source that exists today lands in the feed, plus explicit attention entries for the moments that need a person.
- Adding a new producer is one explicit call at the place the event already happens.
- No change to the existing `/api/events/memories` topic-stream contract.

## Non-goals

- No OS-level Windows toast in v1. The desktop push is an in-app toast plus the unread badge; a native tray balloon is a follow-up phase, contingent on what Avalonia actually supports (to be verified against docs before planning it).
- No Web Push / service worker delivery while the dashboard page is closed in v1: the web push is live over SSE while the page is open (see Open questions).
- No email, webhook, or Slack delivery.
- No action buttons inside a notification (approve/deny stays on its page); v1 deep-links to the owning page.
- No per-user accounts or per-device read state; the feed is machine-scoped, like `commit-leases.json`.

## Constraints

- Every REST response rides the standard envelope (`{ code, message, data }`); SSE passes through raw (established in `docs/superpowers/specs/2026-11-11-standard-envelope-design.md`).
- List ordering is server-side per `docs/sorting-standard.md`; the feed is newest-first by `createdAt`.
- File watching follows `docs/watcher-standard.md` (dirty flag + drain, owner-only watcher, debounce).
- Cross-process coordination uses the shared central agent directory (`CentralAgentDirectory.Resolve()`), the same place `commit-leases.json` lives.
- Chat in Indonesian; code, docs, commits in English.

## Approaches considered

- **A. Reuse the topic stream `/api/events/memories`.** Zero backend work, desktop already subscribes. But frames carry only a topic name: no title, message, source, timestamp, or id, so the center could only show "something changed", and nothing survives a reconnect. Rejected.
- **B. Dedicated typed channel plus REST.** `GET /api/events/notifications` carries full `ElingNotification` payloads; REST serves history and read state; a shared file store coordinates processes. Chosen by the user.
- **C. Hybrid.** Keep the topic stream for page refresh, add the typed feed on top. This is what B effectively is: the topic stream is left untouched and the feed gets its own channel. Adopted as part of B.

## The model

`ElingNotification` in `Eling.Core` (record):

- `Id` (string, ULID — the repo id convention)
- `Kind` (string, snake_case, free-form: `approval_pending`, `update_available`, `activity_memory`, …)
- `Level` (`info` | `success` | `warning` | `error`)
- `Title`, `Message` (human text)
- `Source` (who raised it: process or subsystem, e.g. `tool-approval`, `apiker`, `update-checker`, `topic:skills`)
- `Workspace` (nullable root path when the event belongs to one)
- `Link` (nullable dashboard route, e.g. `/dashboard/approvals`) — persisted from day one so entries never need a migration; the desktop maps the same route onto its own section when it knows it, otherwise it just shows the entry.
- `TargetId` (nullable id of the thing the entry is about, e.g. the approval request id) — lets a producer find and resolve its entry later.
- `DedupeKey` (nullable, store-internal upsert key; persisted but never rendered)
- `CreatedAt` (DateTimeOffset, UTC)
- `ReadAt` (DateTimeOffset?, null = unread)

## Two tiers, one feed

The user's answer to what should notify: **all existing activity**, with attention entries on top.

- **Activity entries** cover everything the system already broadcasts. `MemoryChangeBroadcaster.Notify(topic)` is the single funnel every existing producer already goes through (memory saves from MCP and dashboard, docs writes, skills, databases, codebase rebuilds, runtimes appearing and leaving, audit writes, commit-lease changes, Apiker approvals, …). The broadcaster gains one hook that appends an `info` entry using a topic→title map, so no producer call site changes. Only activity that reaches the dashboard owner today becomes an entry: a peer's event that never reached SSE before cannot appear here either.

Topic names stay as they are (lead decision, 2026-12-14): the map is the only place that knows them for display. Centralizing the SSE topic and endpoint registry is recorded as separate future work, not part of this design.
- **Attention entries** are explicit call sites raising `warning`/`error` with a real message: tool approval filed, Apiker approval filed, update available, Apiker scheduled refresh failed. Person decisions can follow later.

**Badge semantics.** Activity entries are born read (`ReadAt = CreatedAt`); attention entries are born unread. The bell badge, the desktop tray tooltip and the SSE `unread` count therefore measure *needs attention*, not routine activity, while the list still shows everything. "Unread only" and "mark all read" act on attention entries, which is coherent with that.

**Resolution.** An attention entry is not left stale: when the thing it is about is decided or expires, its producer resolves the entry (mark read, rewrite the message with the outcome). Approval entries carry `TargetId` = request id; v1 resolves on dashboard approve/deny and on expiry observed by the waiting gate.

**Dedupe.** A repeating condition upserts instead of appending: publishers pass a `DedupeKey` (e.g. `update_available`, `apiker_refresh_failed:<specId>`), and an existing entry with the same key is refreshed (new `CreatedAt`, cleared `ReadAt`, updated message) keeping its `Id`, so an hourly check does not bury the feed. Activity entries always append: each is a distinct event.

**Eviction.** Cap 500 entries. Eviction drops the oldest *read* entry first; an unread entry is never dropped while any read entry exists. Activity entries are read-by-default, so a burst of routine traffic cannot push out an unread approval. The cap stays a tunable constant.

Noise control otherwise lives in the UI: filter chips (All / Needs attention / per source), unread-only.

## Shared store (cross-process)

Mirrors the commit-lease split: contract in `Eling.Core.Notifications` (`INotificationStore`, `INotificationPublisher`, `JsonNotificationStore`), coordination in `Eling.Backend`.

- One file, `notifications.json`, in the shared central agent directory, with a `.lock` file for mutations and atomic temp-file + move writes (same approach as `ApikerApprovalStore` / the commit-lease store).
- Any process may append (an MCP host filing an approval runs in its own process); the dashboard owner watches the file (`NotificationFileWatcher`, modeled on `CommitLeaseFileWatcher`) and broadcasts.
- A corrupt or missing file logs a warning and starts empty; it never crashes a host.

## SSE

`GET /api/events/notifications` in `DashboardRoutes.MapSseEvents`, backed by a typed `NotificationBroadcaster` (the `CommitLeaseBroadcaster` / `CodebaseRebuildBroadcaster` pattern).

- Every frame is a full snapshot `{ notifications: [...], unread: n }` of the capped feed, not a delta. Precedent: the commit-lease broadcaster hands every subscriber a full state transfer, so a duplicate frame is indistinguishable from the original and a reconnect resyncs without an extra REST call.
- The first frame is the current snapshot; then one frame per change (new entry, resolve, read, read-all, clear).
- Changes are signalled by the in-proc return channel and by the file watcher, so a write from another process reaches every subscriber.

## REST

All enveloped, all server-sorted newest-first:

- `GET /api/notifications?limit=&unreadOnly=` — history (default limit 50, clamped to the cap).
- `POST /api/notifications/read` body `{ ids: [...] }` — mark entries read.
- `POST /api/notifications/read-all`
- `DELETE /api/notifications` — clear the feed.

Mutations also publish a new snapshot, so both surfaces update instantly.

## Dashboard (Next.js)

- A client `NotificationProvider` mounted in the dashboard layout: REST history on mount, one `EventSource` to `/api/events/notifications` with the existing reconnect behaviour, state in a reducer.
- Bell button with unread badge inside `DashboardHeader`, so every page carries it.
- **Display is opt-in, per browser, default off.** The feed and the badge are always recorded server-side, but in-app toasts only appear after the person flips "Enable notifications" in the panel. The choice is stored in `localStorage`; the toggle is the only gate, no server setting. Browser Notification permission and Web Push are out of scope in v1.
- Panel lists entries with level colors, relative time, per-item and mark-all-read, clear-all, unread-only and source filters. Opening the panel does not auto-mark; marking is explicit (a toast a person never looked at must not silently clear).
- An incoming frame raises a toast only when display is enabled, reusing the existing toast pattern.
- An entry with a `Link` navigates to that route when clicked.

## Desktop (Avalonia)

- `NotificationStream` on `SseStream` (`api/events/notifications`), mirroring `CodebaseRebuildStream`.
- `NotificationCenterViewModel`: observable collection, unread count, mark-read and clear commands.
- Bell button plus flyout list in the main window header; an in-app toast overlay on arrival; tray tooltip reflects the unread count.
- No opt-in toggle is planned on desktop for v1 (the user asked for opt-in on the web dashboard); an "alerts" setting can be added if the desktop proves noisy.
- The desktop shares the same file and stream, so it stays consistent with the dashboard and with instances started from the tray.

## Error handling

- Backend unreachable: both surfaces keep the last list; SSE reconnects with the existing backoff in `SseStream`; the desktop status line already shows stream state.
- A file mutation that loses the lock race retries once, then logs a warning and surfaces the failure to the caller (an approval must never be swallowed by a notification failure).
- Notification failures never turn a successful action into an error: publishers are best-effort, like `NotifyAsync` in `SkillService`.

## Testing

- **Core:** store round-trip, cap overflow order (read first, unread kept), upsert by dedupe key, resolve, read/read-all, atomic write under lock, corrupt file fallback.
- **Backend:** REST endpoints with the envelope; SSE first-frame snapshot and a delta after a mutation; watcher-driven broadcast from a second process write; server-side ordering; the topic hook writes one read entry per `Notify` with the mapped title.
- **Dashboard:** vitest for the reducer (unread count, dedupe, read, resolve), panel rendering, SSE frame parser, and the opt-in gate (no toast while disabled).
- **Desktop:** stream frame mapping and view-model tests.
- **Manual:** dashboard on 4427 against 4417, desktop build; verify a pending approval appears on both within a second, marking read in one clears the badge in the other, a decided approval stops looking pending, and no toast appears on the dashboard until enabled.

## Phasing

1. Core contract + `JsonNotificationStore` + tests.
2. Backend broadcaster, file watcher, SSE route, REST endpoints, topic hook + tests.
3. Dashboard provider, bell, panel, toast with the opt-in gate.
4. Desktop stream, view model, header flyout, toast.
5. Attention producers (approvals + resolution, update, apiker refresh).
6. Manual end-to-end verification on the dev servers.

## Calls I made (check these)

- **Dedicated typed channel instead of the topic stream** — user's pick after seeing the trade-offs.
- **JSON file, not SQLite** for the store: it must be shared across unrelated processes without a database dependency, exactly like the commit-lease store.
- **Full snapshot per SSE frame**, not deltas: bounded by the 500 cap, and it makes reconnects and duplicate frames harmless.
- **Shared read state** across dashboard and desktop, not per-device.
- **All existing activity becomes an `info` entry via the broadcaster hook, born read**, so the badge counts needs-attention only; noise control is UI-side filters, not server-side suppression.
- **Attention entries resolve** when their subject is decided or expires, and **repeating conditions upsert by dedupe key** instead of appending.
- **Eviction never drops an unread entry while a read one exists.**
- **`Link` and `TargetId` on the model from day one**, avoiding a later migration of `notifications.json`.
- **Dashboard display is opt-in per browser (`localStorage`, default off)**; the feed itself is always recorded.
- **Explicit mark-read, not auto-read on panel open.**
- **No OS toast in v1**; the desktop push is an in-app toast + badge, and the web push is live-over-SSE while the page is open.
- **No topic rename now** (lead decision, 2026-12-14): the notification center uses the topic→title map; centralizing the SSE topic/endpoint registry is separate future work.
- **Attention producers stay at the current four** for v1; shell job completion, scheduled task results and backend errors can each be added later as one call site.
- **"Enable notifications" gates in-app toasts only** in v1; browser Notification permission and Web Push are out of scope.

## Open questions

None outstanding. The two earlier questions are settled in the calls list above; flag them if either default is wrong.
