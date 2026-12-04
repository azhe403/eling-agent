# Design: Installable PWA for Eling Dashboard

**Date:** 2026-11-26
**Status:** Proposed
**Scope:** `src/frontend/Eling.Dashboard` only

## 1. Intent and why

The browser does not currently recognise the Eling dashboard as an installable web app. The user wants the ordinary PWA benefits — a launcher icon and a standalone window instead of a browser tab. The first slice deliberately stops at installability: it adds no cached data and no new runtime behaviour, so it cannot make the dashboard show stale memories or a stale UI after a rebuild.

## 2. Goals

- Chrome/Edge offer **Install app** for the dashboard at `http://127.0.0.1:4417` (and at `http://localhost:4427` in dev).
- The installed app opens `/dashboard/` in a standalone window with an Eling icon.
- No backend code changes and no new npm dependencies.
- Nothing from `/api/*` is written into browser storage.

## 3. Non-goals

- Offline access to dashboard data — the backend must be running.
- Service worker, offline shell, push notifications, background sync — deferred to a separate change.
- Cross-origin or LAN installation: a PWA is scoped to one host + port, so installing from 4427 does not install the 4417 app.
- Changing how the dev server binds (`next dev -H 0.0.0.0 -p 4427` stays as-is; unlike the backend, it is reachable from the same LAN).

## 4. Anti-goals

- Caching `/api/*` responses: that puts memory content into the browser profile and risks stale data.
- Cache-first service worker that serves an old UI after a static-export rebuild.

## 5. Constraints

- Next.js 16.4.5, `output: "export"` and `trailingSlash: true`; the export lands in `out/` and is served by the ASP.NET backend owner, which binds only IPv4/IPv6 loopback.
- The backend uses default `UseStaticFiles()` with no custom MIME map. Use a `manifest.json` file (`application/json`, accepted by Chromium) rather than `.webmanifest`, whose MIME type is not registered here.
- Files under `public/` are copied verbatim into the export root — no build-time code is needed.
- Tab titles follow the existing convention (`Eling - {Page}` / `Eling Dev - {Page}`). The manifest name is a static file and cannot follow the environment, so it stays `Eling Dashboard` in both — this is an accepted call, not a user decision.
- Never run `pnpm build` while the 4427 dev server is running: both share `.next/` and it wedges Turbopack. Build with a separate `distDir` or wait for the dev server to stop.
- Repo conventions: no new dependencies, CHANGELOG entry required, commit only after explicit user approval, no git worktrees.

## 6. Approaches considered

1. **Manifest + icons + `<head>` links only — chosen.** Chromium removed the service-worker-with-fetch requirement for install (mobile 108, desktop 112), so this is sufficient for the install prompt. It adds no JavaScript runtime, no cache, and no stale-UI risk. Cost: no offline shell; the installed app still needs the backend up.
2. **Manifest + icons + service worker with a precached shell.** Would let the window open while the backend is down, but hashed Next.js chunks plus `trailingSlash: true` make precaching brittle, and a cache-first strategy can serve a UI from a previous build. Deferred until there is a real need and a versioned invalidation story.
3. **Next.js `src/app/manifest.ts`** to generate the manifest from env at build time. Would allow a dev-specific app name, but that is cosmetic; a plain static file is simpler and behaves identically in dev and in the export. Rejected.

## 7. Decided implementation

- Create `public/manifest.json`: `name` "Eling Dashboard", `short_name` "Eling", `start_url` "/dashboard/", `scope` "/", `display` "standalone", `theme_color` and `background_color` taken from the dashboard's existing colour tokens, and two icons.
- Create `public/icons/icon-192.png` and `public/icons/icon-512.png`: a flat icon based on the `Brain` mark already used in the sidebar, with enough padding to serve as `any maskable`. Generate locally without adding dependencies; do not use an image generator (user accepted this default).
- Edit `src/app/layout.tsx` `<head>`: `<link rel="manifest" href="/manifest.json" />`, `<meta name="theme-color" ... />`, `<link rel="apple-touch-icon" ... />`, and `<meta name="apple-mobile-web-app-capable" content="yes" />`.
- No service worker in this change.

## 8. Verification

- `pnpm --filter eling-dashboard exec tsc --noEmit` (never `pnpm build` while 4427 is live).
- Static export with a separate `distDir`; assert `out/manifest.json` and both icons exist.
- Live check at `http://127.0.0.1:4417`: DevTools → Application → Manifest reports no errors and the browser offers **Install app**; launching it opens a standalone `/dashboard/` window.
- Add a CHANGELOG.md entry. Do not commit without asking first; if asked, take the Eling commit lease before staging.

## 9. Left to the builder

- Read the exact `theme_color` / `background_color` values from `src/app/globals.css` rather than inventing hex codes.
- Choose a local, dependency-free way to rasterise the icon; if none is available, ask the user instead of installing a package.
- Turn this design into an implementation plan with `writing-plans`.
