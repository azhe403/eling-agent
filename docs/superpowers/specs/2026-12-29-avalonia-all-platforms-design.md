# One Avalonia Client for Desktop, Web and Mobile (design)

**Date:** 2026-12-29
**Status:** draft, waiting for review
**Layers:** `Eling.Desktop` (split), new client projects, `Eling.Backend` (static hosting), `Eling.Dashboard` (retired at the end)
**Builds on:** `docs/desktop-dashboard-parity.md`

## Problem

Two user interfaces show the same backend: the Next.js dashboard and the Avalonia desktop. Every page is
built twice, in two languages, and the two drift apart. There is nothing for phones.

## Goals

- One C# client code base for desktop, browser and phone, with every feature on each. The phone platform is Android.
- The backend serves the browser build from its own port, as it serves the dashboard today.
- The desktop stays usable after every step.
- The Next.js dashboard stays until the new web client is good enough, and the user can switch between
  the two.
- Next.js is removed at the end.

## Non-goals

- Changing the backend API for its own sake. It changes only where a client needs it.
- A port of the chat engine into the client. The client stays a client of the backend.
- Offline use.
- iOS.
- App store publishing. The first phone build is installed by hand.

## Anti-goals

- A second copy of a page for one platform where an adaptive layout would do.
- A platform check scattered through view models.
- A migration that leaves the desktop unbuildable between steps.

## State of the code (measured 2026-12-29)

- `src/desktop/Eling.Desktop`: one `net10.0` project, about 380 `.cs` and 34 `.axaml` files.
- It references `Eling.Core`, a backend library; about 20 files use it (database, Apiker, scope,
  workspaces, serialization, logging).
- Window bound: `MainWindow`, `CloseToTrayDialog`, the toast and notification services, tray.
- File or process bound: `DesktopSettingsStore`, `AccessCredentialStore`, `BackendSupervisor`,
  `TerminalLauncher`, `LinuxDesktopEntry`, `MacNotificationService`, `ClaudeSignInViewModel`, and two
  Apiker view model files.
- `AvaloniaEdit` with `TextMate` highlighting depends on a native component.

## Approaches

**A. Shared project plus one small head per platform (chosen).** The usual Avalonia structure. Cost:
a one-time move and platform interfaces.

**B. Desktop project multi-targeted for every platform.** Fewer projects, but the SDKs differ and the
file would fill with conditions. Rejected.

**C. A new client written from scratch.** Rejected: most of the desktop already exists and reaches
parity.

## Target structure

```text
src/contracts/Eling.Contracts     DTOs and pure helpers shared with the backend, no server dependency
src/client/Eling.Shared           views, view models, services, styles
src/client/Eling.Desktop          window, tray, files, processes, updater
src/client/Eling.Browser          WebAssembly start, index.html, browser storage
src/client/Eling.Android          activity, notifications, secure storage
```

`Eling.Core` references `Eling.Contracts`, not the reverse. No client project references `Eling.Core`.

The shared project is `Eling.Shared`. The desktop head keeps the name `Eling.Desktop`, so
its binary and the updater stay as they are.

### Platform differences

One interface per concern in `Eling.Shared`, implemented in the heads: settings, secrets, notifications,
dialogs and overlays, file picking, opening a terminal, running a local backend, updating. A feature a
platform cannot offer is absent there and says so; it is not faked.

### Layout

Each page has one view model. A page that does not fit a narrow window gets a second arrangement chosen
by width, not by platform.

| Wide | Narrow |
|---|---|
| sidebar, list and detail side by side | stacked screens with back |
| tables | rows as cards, or horizontal scroll |
| request and response side by side | tabs |
| context menu | long press or a menu button |
| resizable panel | bottom sheet |
| editor in a pane | full screen with a symbol key row |

Narrow navigation: a bottom bar with Chat, Approvals, Memories and More. More lists every other page.

## Serving and addresses

| | Old dashboard | New client |
|---|---|---|
| Installed, during transition | `4317/dashboard/...` | `4317/dashboard-v2/...` |
| Installed, after removal | gone | `4317/dashboard/...`, `/dashboard-v2/*` redirects |
| Development | `4427/dashboard/...` | `4427/dashboard-v2/...`, forwarded to the browser dev server on 4437 |

- The base path is configuration, never written into the code.
- Page names match on both sides, so switching keeps the page and the selected workspace.
- A page the new client does not have yet links to the old one and says why.
- The backend keeps listening on loopback. A phone reaches it through the existing tunnel with
  Cloudflare Access; opening the port to the network is not part of this design.
- The backend keeps serving older clients: desktop, web and phone builds are not released together.

## Loading and caching

Caching speeds every visit after the first. The first visit is made faster by sending less.

### First visit

- Release builds are trimmed, and the files are compressed at publish time (Brotli, gzip fallback); the
  backend serves the compressed file instead of compressing per request.
- `index.html` shows a light loading screen with progress before the runtime arrives.
- Unused culture data and packages are left out.
- AOT is off unless step 0 shows it is worth the larger download.

### Later visits

| File | Cache rule |
|---|---|
| runtime and assemblies with a content hash in the name | kept for a year, `immutable` |
| `index.html`, the boot manifest, the service worker | always revalidated |

- A service worker keeps the application files, so a reload does not wait for the network. It does not
  cache `/api/*`.
- A new version is downloaded in the background and offered with a reload button; it is never swapped
  under a running page.
- Only changed files are downloaded after an update.

### Data

- A page opened before shows its last result at once and refreshes it. The cache lives in memory and ends
  with the tab.
- Nothing from the API is written to browser or device storage: memories, queries and connections may be
  sensitive. Only settings and layout choices are stored.
- Data is dropped when the backend address or the signed-in identity changes.

On desktop and Android the application is installed, so only the data rules apply.

## Steps

Each step ends with a working desktop and its tests passing.

| Step | Content | Done when |
|---|---|---|
| 0. Trial | A throwaway browser head with the Apiker editor and one large table, inside a narrow and a wide window | the questions below are answered |
| 1. Split | Move the shared code to `Eling.Shared`, keeping `Eling.Desktop` as the desktop head, no visible change | desktop behaves as before |
| 2. Contracts | Cut the `Eling.Core` reference | the app project builds without it |
| 3. Browser | Browser head, platform implementations, served at `/dashboard-v2` | every page opens in a browser |
| 4. Parity | Close the gaps of the parity document, add the switch links | parity table has no gaps |
| 5. Adaptive | Narrow arrangements, page by page | every page is usable at phone width |
| 6. Android | Android head, notifications, secure storage | approvals and chat work on a device |
| 7. Retire | Move the client to `/dashboard`, delete `Eling.Dashboard` | one web client |

From step 1 on, CI builds every head that exists.

### Removing Node with the dashboard (step 7)

Node and pnpm leave the repository, not only `Eling.Dashboard`:

- git hooks: Husky is an npm package; point `core.hooksPath` at the hook scripts or use a .NET tool;
- the root `package.json` scripts (dev, test, clean) move to `mise` tasks or `dotnet run` scripts;
- `pnpm-lock.yaml`, `pnpm-workspace.yaml`, `node` and `pnpm` in `mise.toml`;
- the frontend steps in `pre-push` and in both release workflows;
- the dashboard dev server spawning code in `Eling.Backend/Bootstrap`.

Running Node projects through Eling shell jobs stays: that is a feature for users' own code.

### Step 0 compares Avalonia and Uno

Both build the same three screens with invented data: a table of 5,000 rows, a code editor with syntax
highlighting, and a list-and-detail layout that stacks when narrow. .NET MAUI is not tried: it has no
supported Linux desktop and no browser target.

| Measure | How |
|---|---|
| download size and load time, first and cached | measured on the same machine and browser |
| table scrolling and tab memory | measured |
| highlighting editor in the browser | works or not, with the package used |
| copy and paste, find, keyboard | tried by hand |
| existing views that carry over | counted from what the screens needed |
| build time and memory on Linux | measured |

Avalonia stays the choice unless Uno is clearly better on a measure the owner cares about.

### Step 0 result (2026-12-30)

**Avalonia is chosen.** Tried with Avalonia 12.2.2 and Uno 7.0.22. Details:
`2026-12-30-avalonia-vs-uno-trial-results.md`.

| Measure | Avalonia | Uno |
|---|---|---|
| first-visit download, compressed | 5.57 MB | 11.06 MB |
| clean publish | 52 s | 117 s |
| table of 5,000 rows, scrolled by hand in a regular browser | smooth | slow with the toolkit `DataGrid` |
| highlighting editor | `AvaloniaEdit` with XSHD works | Monaco did not start |

- `AvaloniaEdit` needs its theme included (`avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml`).
- `TextMate` needs `Onigwrap` 1.0.11 or newer in the browser head. The grammar engine then tokenizes, but
  `AvaloniaEdit.TextMate` 12.0.0 keeps the page busy for over a minute and never finishes. The browser head
  therefore needs its own colorizer that tokenizes line by line. This is not yet proven and is the first task
  of step 3.
- The embedded browser used during the trial stalls Uno and slows Avalonia; judge only in a regular browser.
- Not measured: tab memory in a regular browser, a tunneled connection, a phone keyboard.

### Step 0 questions

1. Download size and time to first screen, compressed, over a local and a tunneled connection, for a first
   visit and a cached one.
2. Do `AvaloniaEdit` and `TextMate` work in WebAssembly? If not, what highlights code there?
3. Text selection, copy and paste, find in page, input methods on a phone keyboard.
4. Scrolling a table of a few thousand rows.
5. Memory of one browser tab.
6. Which other packages fail to build or run.

**Stop or rethink** when the editor cannot be made to work, or when size or speed is not acceptable to the
owner. The limits are set by the owner from the trial's numbers; none are assumed here.

## Testing

- View model and service tests move with `Eling.Shared` and keep running as they do now.
- Platform implementations are tested in their head's test project where they hold logic.
- A check that no client project references `Eling.Core`.
- Each page is looked at in a wide and a narrow window before its step is done.

## Risks

| Risk | Handling |
|---|---|
| `TextMate` highlighting fails in the browser | own colorizer, proven at the start of step 3 |
| Large download | measured in step 0; trimming and compression |
| Browser text behaves unlike HTML (find, translate, accessibility) | accepted only after the trial |
| The UI is one canvas: no element inspection or selector based automation in the browser | accepted; feedback by screenshot, views tested in Avalonia |
| Moving almost every file collides with other work | step 1 runs alone, on a clean tree |

## Decisions to check

Made by the author.

1. A trial comes before any file moves.
2. New shared project `Eling.Contracts` instead of referencing `Eling.Core` from clients.
3. Android is the only phone platform.
4. Development on 4437 behind 4427.

## Open points

- The size and speed limits for going on after step 0.

## What is left to the builder

Namespaces, the split of interfaces into files, breakpoints in pixels, and the layout inside each narrow
arrangement.
