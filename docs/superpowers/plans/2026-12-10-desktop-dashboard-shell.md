# Desktop Dashboard-Style Shell: Implementation Plan

Spec: `docs/superpowers/specs/2026-12-10-desktop-dashboard-shell-design.md`

## 1. State and persistence

- [x] `DesktopSettingsStore.SettingsDocument` gains `bool? SidebarCollapsed` (defaulted, so existing JSON files still parse).
- [x] `GetSidebarCollapsed()` / `SetSidebarCollapsed(bool)` follow the existing try/catch + logger pattern.
- [x] `MainViewModel` gains `IsSidebarCollapsed`, `SidebarWidth` (304 / 64), `SidebarToggleGlyph`, `SidebarToggleLabel`, `ToggleSidebarCommand`.
- [x] `MainViewModel` gains `ActiveSection`, `ActiveSectionTitle`, and `IsChatActive` / `IsWorkspacesActive` / `IsMemoryActive` / `IsSettingsActive`.
- Verify: `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` - passed.

## 2. Shell XAML

- [x] `MainWindow` default size 1280x800.
- [x] Outer layout `ColumnDefinitions="Auto,*"`; sidebar `Border` on the left with brand header, nav buttons and footer; content column on the right.
- [x] Remove the top bar, the right rail and the bottom status bar.
- [x] `Styles.axaml` gains `Button.nav` (base, `:pointerover`, `.active`).
- Verify: build passed, app relaunched.

## 3. Page header

- [x] Content column becomes `RowDefinitions="Auto,*"` with a 52px header `Border` on top.
- [x] Header left: collapse trigger (`ToggleSidebarCommand`), vertical separator, `Eling / {ActiveSectionTitle}` breadcrumb.
- [x] Header right: SSE live-status pill; tooltip = `ConnectionDetails`.
- [x] Sidebar footer reduced to `StatusText` (the SSE pill moved to the header); nav-level collapse toggle removed.
- [x] SettingsView's own "Settings" title removed (the header names the page).
- Verify: build passed, app relaunched (pid 14844).

## 4. Wrap-up

- [x] `Eling.Desktop.Tests`: 121/121 passed (built with `-o` into a temp folder so the shared `.bin` was not touched).
- [x] Desktop killed, rebuilt and relaunched after every change.
- [ ] Commit held until the user has seen the new layout (standing UI-approval rule).
