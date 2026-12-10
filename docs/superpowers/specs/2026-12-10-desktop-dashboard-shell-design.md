# Desktop Shell: Dashboard-Style Sidebar Design Specification

- **Date:** 2026-12-10
- **Status:** Approved (user chose the native port, explicitly no web view)
- **Target Projects:** Eling.Desktop (`src/desktop/Eling.Desktop`), Eling.Desktop.Tests
- **Extends:** none (first desktop shell spec)

## 1. Overview & Scope

The desktop app's window is a top bar, a 96px right icon rail and a bottom status bar. The dashboard, by contrast, is a left sidebar (brand header, vertical nav, footer) with the content to its right, and every page starts with a shared header row. The user asked for the desktop's overall layout to follow the dashboard's. Native Avalonia only - the user rejected a web view.

### 1.1 In scope (this phase)

- **Two-column MainWindow shell:** left sidebar plus the content column.
- **Sidebar composition:** brand header (icon + "Eling" + "Memory Platform"), vertical nav with the four existing sections (Chat, Workspaces, Memories, Settings), an active-item highlight, and a footer holding the connection status text.
- **Page header:** a dashboard-style header at the top of the content column - collapse trigger, vertical separator and the `Eling / {section}` breadcrumb on the left, the SSE live-status pill on the right (its tooltip carries the backend URL/port details).
- **Collapse:** expanded 304px, collapsed 64px icon rail; the toggle lives in the page header (dashboard's SidebarTrigger position); the glyph flips and the tooltip reads Collapse/Expand.
- **Persistence:** the collapsed flag is stored in `desktop-settings.json` through `DesktopSettingsStore`.
- **Removals:** the top bar, the 96px right rail and the bottom status bar; the duplicated "Settings" title inside SettingsView (the page header names the page now).
- **Default window size:** 1280x800 (saved window bounds still take precedence).
- **View internals stay unchanged** otherwise: ChatView, FoldersView, the inline memory panel (including its 280px scope column) and SettingsView keep their own content layout.

### 1.2 Out of scope (this phase)

- **Page-specific header actions** beyond the live-status pill. The dashboard passes per-page actions into its header; the desktop's actions still live inside each view until they are moved deliberately.
- **Host Browse as a nav entry.** The view exists but is opened contextually today; promoting it to the nav changes behavior and deserves its own decision.
- **Light theme.** The desktop is dark-only; the dashboard's theme toggle has no desktop equivalent yet.

## 2. Approaches considered

- **A. WebView hybrid** (dashboard in a web view, chat native): fastest to show dashboard pages, but the user rejected it - "no web view".
- **B. Chat in the web dashboard, desktop as a thin wrapper:** one UI to maintain, but the chat experience is native today and rewriting it in the dashboard is real work; the user chose to stay native.
- **C. Native port of the dashboard shell to Avalonia:** chosen. No web dependency, consistent native behavior; the cost is that visual parity is approximate.

## 3. Architecture

- `MainWindow.axaml`: outer grid `ColumnDefinitions="Auto,*"`. The sidebar is a `Border` whose inner grid is `RowDefinitions="Auto,*,Auto"` (brand, nav, footer) with `Width` bound to the view model. The content column is `RowDefinitions="Auto,*"`: the page-header `Border` on top, the four named panels below it.
- `MainViewModel`: `IsSidebarCollapsed`, `SidebarWidth`, `SidebarToggleGlyph`, `SidebarToggleLabel`, `ActiveSection` with per-section booleans (`IsChatActive`, ...) and `ActiveSectionTitle`, plus `ToggleSidebarCommand`.
- `MainWindow.axaml.cs`: `ShowOnly` updates `ActiveSection` next to the panel visibility.
- `DesktopSettingsStore`: `SidebarCollapsed` added to `SettingsDocument` with getter/setter.
- `Styles.axaml`: `Button.nav` styles (transparent base, hover, active).

## 4. Implementation phases

| # | Phase | Verification |
|---|-------|--------------|
| 1 | Settings store + view model state (collapse, active section) | `dotnet build` |
| 2 | Shell XAML restructure + nav styles | `dotnet build`, run the app |
| 3 | Page header (breadcrumb, trigger, live pill) + active-state wiring | run the app, click every nav item |

## 5. Risks and open questions

- Avalonia has no shadcn/ui: parity is approximate (spacing, rounded corners, muted palette) and iterations in the running app are expected.
- Four nav items versus the dashboard's seventeen pages: the sidebar is sparse by nature; the collapsed rail keeps it usable on small windows.
- The new default window size only applies on first launch; saved bounds still win.
