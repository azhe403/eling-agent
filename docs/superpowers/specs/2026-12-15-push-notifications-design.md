# Push Notifications (Dashboard Web Push + Desktop OS Toast) — Design

- **Date:** 2026-12-15
- **Status:** Approved (requested by the user; technical details chosen here)
- **Scope:** `src/backend` (`Eling.Core`, `Eling.Backend`), `src/frontend/Eling.Dashboard`, `src/desktop/Eling.Desktop`, tests
- **Context:** delivers the two follow-ups the notification center deferred (`docs/superpowers/specs/2026-12-14-notification-center-design.md`, non-goals: "No OS-level Windows toast in v1", "No Web Push / service worker delivery").

## Intent

The notification center already records every event and streams it over SSE, but it can only reach a person while a surface is open: the dashboard needs the page open, the desktop needs the app window. Attention entries are exactly the ones that should reach a person *outside* the app. This design adds two opt-in delivery channels on top of the same feed - Web Push for the browser dashboard, a native Windows toast for the desktop app - without changing the SSE contract or duplicating what it already delivers.

## Goals

- Attention entries (unread) leave the app: browser push for the dashboard, native OS toast for the desktop.
- Routine activity (born read) never pushes.
- Push is a second consumer of the one feed, not a second feed: same `notifications.json`, same attention producers.
- Per-channel opt-in with an explicit permission request and a test button.
- No new failure mode for producers: a broken push path never fails the action that raised it.

## Non-goals

- No mobile app, email, Slack or webhook delivery.
- No per-user accounts: subscriptions are machine-scoped, like the feed and the commit lease.
- No action buttons inside a push payload; clicking opens the owning route.
- No push for activity entries.
- No macOS/Linux native toast in this phase: the Windows balloon is the verified path, other OSes get a no-op (the in-app toast still runs).

## Channels

| Channel | Surface | Delivered when | Opt-in |
|---|---|---|---|
| In-app toast (existing) | dashboard, desktop | page/window open | dashboard: `eling.notifications.enabled`; desktop: always |
| Web Push | dashboard in a browser | page closed or unfocused | "Browser push" switch in the notification panel |
| Native OS toast | desktop app | window minimized or not focused | "Windows notifications" switch in the notification flyout |

## Backend

### VAPID configuration

- One P-256 VAPID key pair per machine, used by every dashboard origin: the subscription is per browser origin, the key must be stable or existing subscriptions stop validating.
- Resolution order: `ELING_WEB_PUSH_PUBLIC_KEY` / `ELING_WEB_PUSH_PRIVATE_KEY` (base64url) when both are set; otherwise keys are generated once by the WebPush library and persisted at `CentralAgentDirectory.Resolve()/web-push-vapid.json`.
- `ELING_WEB_PUSH_SUBJECT` overrides the JWT subject (default `mailto:eling@localhost`).
- `ELING_WEB_PUSH_DISABLED=1` turns the whole channel off; the config endpoint then reports `enabled: false`.
- The private key never leaves the backend and is never returned by an endpoint.

### Subscription store

`Eling.Core.Notifications`, mirroring `JsonNotificationStore`:

- `WebPushSubscription(string Endpoint, string P256dh, string Auth, string? Label, DateTimeOffset CreatedAt)`.
- `IWebPushSubscriptionStore { ListAsync, UpsertAsync, RemoveAsync(endpoint), RemoveManyAsync(endpoints) }`.
- `JsonWebPushSubscriptionStore` on `web-push-subscriptions.json` in the shared central agent directory: cross-process mutex, atomic `.tmp` + move write, corrupt file starts empty with a warning.
- Upsert is by endpoint: re-subscribing the same browser refreshes its keys instead of duplicating it.

### Sender and dispatcher

- `WebPushSender` (WebPush NuGet package) sends one JSON payload to every stored subscription and reports `(sent, failed, removed)`; a 404/410 answer removes that dead subscription.
- `WebPushDispatcher` is the attention trigger. It subscribes to `NotificationBroadcaster` (the same full-snapshot channel the SSE clients use) and:
  - seeds the known set from the first frame without pushing, so a restart never re-pushes the backlog;
  - pushes an entry only when `ReadAt == null` and it is either new or became unread again (a dedupe upsert that cleared `ReadAt`);
  - remembers ids across frames, so one attention entry is pushed once.
- Running in the dashboard-owner process and reading the shared file means an approval filed by an MCP host or the scheduler reaches push exactly like it reaches SSE - the producer needs no push code at all.
- The payload is `{ id, title, body, link, level, source }`; the service worker renders it and opens `link` on click.

### Endpoints (owner mode, enveloped)

- `GET /api/notifications/push/config` → `{ enabled, publicKey, subject }` (`publicKey` null when disabled).
- `POST /api/notifications/push/subscribe` body `{ endpoint, keys: { p256dh, auth }, label? }` → 204. Validates an http(s) endpoint and non-empty keys; rejects oversized values.
- `POST /api/notifications/push/unsubscribe` body `{ endpoint }` → 204, idempotent.
- `POST /api/notifications/push/test` → `{ sent, failed, removed }` for a synthetic entry, so the person can prove delivery without waiting for a real approval.

## Dashboard (Next.js)

- `public/sw.js`, served as `/sw.js` by both the dev server and the static export:
  - `push`: parse the payload and `showNotification(title, { body, tag: id, data: { link } })`, skipped when a dashboard client is focused (SSE already showed it there - no double delivery);
  - `notificationclick`: focus an open client and navigate it to `link`, otherwise `clients.openWindow(link)`.
- `src/components/notifications/web-push.ts`: `urlBase64ToUint8Array`, service-worker registration, `Notification.requestPermission()`, `pushManager.subscribe({ userVisibleOnly: true, applicationServerKey })`, and the REST calls. Every failure returns a status the UI can show; nothing throws into the provider.
- The provider gains `pushEnabled` (persisted at `eling.notifications.push`), `setPushEnabled` (permission → subscribe → POST, or POST unsubscribe → local cleanup) and `sendTestPush`.
- The panel gains a "Browser push" section with the switch, the permission state line and a Test button; the existing "Enable notifications" switch stays the in-app gate.

## Desktop (Avalonia)

- Avalonia 12 exposes no OS notification backend: `WindowNotificationManager` renders in-window, and `TrayIcon` has no balloon API (checked in the 12.2.1 XML docs). The native path is therefore `Shell_NotifyIcon` with `NIF_INFO` via P/Invoke: a hidden notification-area icon whose balloon Windows renders as a real toast (Action Center), no package identity or extra NuGet dependency required.
- `INativeToastService { bool IsSupported { get; } bool Show(string title, string message); }`
  - `WindowsBalloonToastService`: creates a message-only window + hidden icon on first use, shows the balloon, disposes the icon. Windows only; every native call is guarded and logged, never thrown.
  - Non-Windows (or a failed shell) → `IsSupported` false and `Show` returns false; the app keeps running.
- The existing in-app `LatestToast` is untouched.
- Gating: `DesktopSettingsStore.OsToastEnabled` (default off) **and** the main window inactive or minimized. `MainViewModel.IsWindowActive` is maintained by `MainWindow` (`Activated`, `Deactivated`, `WindowState` changes) and read through a delegate at toast time.
- `NotificationCenterViewModel` gains `OsToastEnabled`, `IsWindowActive`, `NativeToastSupported`, `TestNativeToastCommand`, and the native-toast call next to the in-app toast.
- The notification flyout gains the "Windows notifications" checkbox and the Test button.

## Error handling

- A push failure never fails the notification write or the action that raised it: the dispatcher logs and moves on.
- A dead subscription (404/410) is removed; other failures keep it for a retry.
- Service-worker registration or permission failure leaves the SSE path untouched and surfaces as a status line in the panel.
- The desktop toast no-ops off Windows or when the shell refuses, with a debug log; it never crashes the app.

## Testing

- **Core:** store round-trip, upsert-by-endpoint, remove, corrupt file fallback, concurrent writers.
- **Backend:** endpoints envelope + validation; dispatcher pushes only new unread entries, never the first frame, once per id, again after a dedupe re-raise; dead subscription pruned; test endpoint sends.
- **Dashboard:** base64 conversion, subscribe flow with permission granted, denied permission leaves no subscription, unsubscribe posts the endpoint.
- **Desktop:** gating table (inactive+enabled → toast; active → none; disabled → none), test command, settings persistence.
- **Manual:** dashboard on 4427 against 4417 with a real browser for Web Push; desktop build for the Windows toast.

## Verification limits

- Web Push end-to-end needs a real browser permission and a live push service; this session verifies it with unit tests around a faked sender/subscription instead.
- The native balloon can only be *seen* on an interactive Windows desktop; this session verifies the gating logic and that the service is guarded, and reports the display path as unverified.

## Calls I made

- **WebPush NuGet library** for RFC 8291 encryption/JWT instead of hand-rolled crypto: the user suggested it, nuget.org is reachable, and the alternative is exactly the code that must not be hand-rolled.
- **Dispatcher on the broadcaster** instead of decorating `INotificationPublisher`: only the broadcaster sees writes from every process (MCP host, scheduler), so one hook covers all producers.
- **Upsert by endpoint** for subscriptions; **machine-scoped** like the feed.
- **Shell_NotifyIcon balloon** for the desktop: no package, no TFM change, works unpackaged; `WindowNotificationManager` cannot leave the window and Avalonia has no OS backend.
- **Gating by window state at toast time** (a delegate), so an instance switch or a focus change never leaves a stale flag.
- **Skip the service-worker notification when a dashboard client is focused**, so SSE and push never double-deliver.

## Implementation notes (2026-12-16)

- The WebPush package and the sender types (`WebPushOptions`, `WebPushSender`, `IWebPushSender`, `WebPushPayload`, `WebPushSendResult`) ended up in `Eling.Core.Notifications` rather than `Eling.Backend`: the store already lives there, and a `.csproj` change under `Eling.Backend` forces the pre-commit hook's whole API suite. `WebPushDispatcher` and `WebPushEndpoints` remain in `Eling.Backend`, registered only by the dashboard owner.
- Commits: `13a4eca` (core), `fa26d1d` (backend), `ac79960` (dashboard), `1b87b74` (desktop).
- Not verifiable here: a real browser Web Push round-trip and the visible Windows toast. Everything else is covered by the tests listed in the plan.

## RCA and fix (2026-12-16): Firefox shows no push notification

**Evidence from the running Development host:** `GET /api/notifications/push/config` resolves (`enabled: true`, public key present); `web-push-subscriptions.json` holds one Firefox 163 autopush subscription; both test sends to `updates.push.services.mozilla.com` returned **201**. VAPID, encryption, dispatch and storage were therefore healthy - the failure was display-side.

**Root cause:** the service worker skipped `showNotification` whenever a dashboard client had focus. A person tests from the open dashboard, so the push was delivered and then deliberately not shown. Firefox also treats a push without a visible notification as a `userVisibleOnly` violation that can cost the subscription.

**Secondary Firefox gaps:** `pushManager.subscribe` was called right after `register()` while the worker could still be installing (Firefox refuses until it is active); the registration could be served from the HTTP cache, so a stale push-less worker could swallow pushes; a browser-rotated subscription (`pushsubscriptionchange`) was never re-posted, leaving a dead endpoint stored.

**Fix:** always show the notification (the entry id stays the tag, so a repeated snapshot replaces instead of stacking); wait for `navigator.serviceWorker.ready` with a 10 s cap before subscribing; register with `updateViaCache: "none"`; renew the subscription in `pushsubscriptionchange` and drop the old endpoint. The earlier "no double delivery" call is superseded: the in-app SSE toast and the push are separate opt-ins, and the browser's visibility contract wins.

**Tests:** `sw.test.ts` (payload shown, shown while focused, malformed payload fallback, click focus/open, subscription renewal) and `web-push.test.ts` (uncached registration, active-worker wait, active-worker timeout, denied permission, unsubscribe).
