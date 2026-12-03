# Apiker Module Spec Binding Design Specification

- **Date:** 2026-12-01
- **Status:** Approved (2026-12-01), implemented
- **Target Projects:** `Eling.Backend`, `tests/Eling.Backend.Tests`, `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-11-30-apiker-design.md`. This spec replaces its rule that a re-import only replaces requests owned by one spec source.

---

## 1. Intent

A module is bound to one OpenAPI document so it can be reimported at any time. Before this change the URL was stored but never shown, every import added another binding (a module ended up with twice as many requests as its document had operations), every refresh issued new request ids, and a failed refresh did not say why.

**Non-goals:** authentication for fetching a spec, and a stored history of past imports.

## 2. Approaches

1. **One binding per module, merge on reimport (chosen).** Importing again replaces the binding; requests are matched by operation id so ids survive.
2. **Several bindings per module.** Allows combining documents, but needs a way to tell them apart and keeps the duplicate-import trap.
3. **Reimport as a plain second import.** No new rules, but ids change every time and open tabs and agent references break.

The user chose approach 1 and asked for scheduled reimport controls in the dashboard as part of it.

## 3. Behavior

| On reimport | Result |
|---|---|
| Operation still present | Updated in place; request id and creation time kept |
| Operation added or removed | Request added or removed; open tabs follow |
| Duplicates left by earlier imports | Collapsed to one set; the first copy keeps its id |
| Manual requests, environments, Scratchpad | Untouched |
| Fetch or parse failure | Data unchanged; the reason is stored on the binding and shown |
| Module rebound while a fetch is running | The stale document is discarded |
| Schedule edited while a fetch is running | The edit is kept |

- Importing from another URL keeps the schedule. Binding to a file turns it off, and reimporting a file means choosing the file again.
- Host rules apply to scheduled runs only. A reimport the user asks for behaves like the first import.
- The minimum schedule interval is 60 minutes.
- Environments are seeded from `servers` only when the module has none, for both URL and file imports.

### 3.1 Folder structure (added 2026-12-01)

The user requires an import to keep the document's folder structure.

- A request's folder is the operation's first `tags` entry. A `/` inside the tag nests folders; blank segments are dropped. An operation without a tag sits directly under the module.
- Folders follow the order of the document's top-level `tags` list, otherwise the order in which they first appear.
- The folder is stored on the request (`folder`), not as a child module, so the module keeps one binding and one environment set.
- A reimport takes the folder from the new document and keeps the request id.
- The sidebar shows collapsible folders with a request count, closed by default; the open set is remembered in the browser.
- Requests imported before this change have no folder until the module is reimported.

### 3.2 Module actions (added 2026-12-01)

- OpenAPI import is offered only from the selected module's binding card, because a module has to exist first. There is no global import action. Curl import stays in the sidebar since it goes to the Scratchpad.
- The binding card has **Edit module**: name, parent (or root) and description. The module's own subtree is not offered as a parent, and the server still refuses cycles and depth above ten. Child modules move with it; inherited environments follow the new parent.
- `apiker.json` and the Apiker `config.json` are written indented.
- A module with requests or child modules can be collapsed from the chevron beside it, hiding both. Modules start expanded and the collapsed set is remembered in the browser. Clicking the name only selects the module. Checked in the browser, including after a reload.

### 3.3 Base URL management (added 2026-12-01)

This delivers the environment editor required by §3.8 of the 2026-11-30 spec, which had not been built.

- An **Environments** button (hamburger icon, no text) in the page header, right of the environment dropdown, opens an **Environments** dialog for the module selected in the sidebar (named in the title). It replaces the earlier inline card. It is hidden when no module is selected.
- The dialog has two panes (stacked on narrow screens): the module's own environments plus **New environment** on the left, and the form for the chosen one on the right. The default is preselected. Setting the default is the form's checkbox followed by Save; Delete is in the form and asks for confirmation.
- Switching entry or closing the dialog with unsaved edits asks before discarding them.
- A module without its own environments gets an empty form and a note naming the inherited environment and its owner. Inherited ones are edited on their owner.
- The dropdown follows the open endpoint's module while the button follows the sidebar selection, so they can refer to different modules.
- An environment has a name, a base URL and optional default headers, entered one `Name: value` per line.
- The server now refuses blank names and names that repeat within a module, ignoring case.
- An open endpoint shows its method and effective URL, or says that no base URL is available.
- Known gap: a `Content-Type` default header is still not applied by the request executor.
- Checked in the browser against a local echo server: an environment on a parent module was inherited by a child, and a run reached the joined path with the header.

### 3.4 Page layout (added 2026-12-01)

- The Apiker page, like Databases, always starts with the app sidebar collapsed. It can be expanded while on the page.
- Toggling the sidebar while it starts collapsed (these routes, or a viewport under 1024px) is no longer saved, so other pages return to the saved preference.
- Checked in the browser with in-app navigation, from both an open and a collapsed preference.

### 3.5 Environment selector (added 2026-12-01)

- A dropdown at the right of the page header picks the environment runs use. It follows the open endpoint's module, or the selected module when nothing is open, and is hidden for Scratchpad entries.
- It lists the module's own and inherited environments; for a repeated name the nearest module wins, as on the server.
- The choice is by name, applies to every module that has that name, and is remembered in the browser. A module without it shows and uses its default.
- Choosing does not change the module default, so agent runs are unaffected. The page sends a name only when the module has it.
- Checked in the browser against a local echo server: switching changed the previewed URL, the path and headers received, and nothing in the saved default.

### 3.6 Endpoint tabs (added 2026-12-01)

- Open endpoints form one row above the request card. The method is coloured and the path is shortened before its last segment, with the full name as tooltip and accessible label.
- The row scrolls sideways without a visible scrollbar; the mouse wheel moves it, and activating a tab scrolls it into view.
- The first shadcn version rendered the row beside the card: the generated `tabs.tsx` used `data-horizontal:` variants while Base UI sets `data-orientation`. `tabs.tsx` now selects on `data-orientation`. It had passed DOM-only checks, so layout changes need a visual check.

### 3.7 Module dialog (added 2026-12-01)

- The inline module card is replaced by a dialog opened by a settings icon beside each module name in the sidebar (it first shipped as a **Module** header button). The icon shows on the selected row, on hover or focus, and always on touch screens; clicking it also selects that module. Where earlier sections mention the module or binding card, this dialog is meant; OpenAPI import is still offered only from a selected module.
- While a module's last import has failed, its icon stays visible with a red dot, a matching tooltip and screen-reader text.
- It holds the source, operation count, last run and error, Reimport, Change source, the schedule, and Edit module. Save schedule is disabled until the schedule changes.
- Change source, Import OpenAPI and Edit module close this dialog before opening their own.

### 3.8 Request and response panels (added 2026-12-01)

- An open endpoint is one panel: caption, method with the URL exactly as it will be sent, **Send**, then path parameters, query parameters and, for POST, PUT, PATCH, DELETE or a stored body, a multi-line body. It replaces the shared **Run inputs** card.
- Inputs, the response and the sending state belong to a tab. They are not saved, and closing the tab drops them. A late response lands on its own tab.
- Send is disabled while a path parameter is blank, while there is no base URL, and while that tab is sending.
- The response panel shows status and reason, duration, the body (JSON indented and wrapped) and the headers; a failure shows its reason.
- Server: `variables` also fill `{name}` path parameters, URL-encoded. A query value left as `{{name}}` is dropped. `Content-Type` and other content headers are sent on the body; without one, a body that parses as a JSON object or array is sent as `application/json`, otherwise `text/plain`. Credential headers are removed on a cross-host redirect in any letter case.
- Found by running the feature against a local echo server; before this, path parameters and `{{name}}` text reached the server literally and a configured `Content-Type` was silently lost.

- The arrow and the module name are one button: clicking it selects the module and expands or collapses it. A module with nothing inside has no arrow and is only selected.

- **New module** and **Import curl** are items in a hamburger menu beside the **Modules** title, replacing two full-width buttons.

- On wide screens the module list is resizable by dragging its right edge (220 to 640 px, never more than half the window). The arrow keys, Home and End also resize it, and a double-click restores 280 px. The width is remembered in the browser.

### 3.9 Module settings tab (added 2026-12-01; replaces the dialogs in 3.2, 3.3, 3.5 and 3.7)

- The sidebar settings icon opens, or focuses, one tab per module beside the endpoint tabs. The **Module**, **Environments**, **Edit module** and **Import OpenAPI** dialogs, and the header environments button, are removed. The header keeps the run-environment dropdown. Dialogs remain for New module, Import curl and confirmations.
- The tab has its own side navigation (a row on narrow widths): **General**, **OpenAPI source**, **Environments**. It opens on the source when the last import failed.
- General: name, parent and description, with Save enabled only when changed, and **Delete module**, whose confirmation states how many child modules and endpoints go with it. Deleting closes the tabs of everything removed.
- OpenAPI source: the binding, Reimport, the schedule, and an inline import form (URL or file) shown when unbound or after **Change source**. The unused spec name field is gone; the page derives the name the endpoint requires.
- Environments: the module's own list beside its form, stacked when narrow.
- Sections and module tabs stay mounted, so unsaved edits survive switching; the navigation marks an edited section, and closing a tab with edits asks first. Leaving the page still drops them.

- A module with child modules has no **OpenAPI source** section, so it cannot be bound. If it is already bound, the section stays so the binding can still be managed. This is a dashboard rule; the server does not enforce it.

### 3.10 Restoring the workspace (added 2026-12-01)

- Follows the page-state convention in `src/lib/persisted-state.ts`; it had been missed for tabs until now.
- Kept in the browser across reloads and visits to other pages: the open tabs, the active tab (`?tab=` first, then the saved value), the selected module and each module tab's section. Folders, collapsed modules, sidebar width and run environment were already kept.
- Saved tabs are validated on read, and tabs whose request or module no longer exists are dropped once the tree loads. A `?tab=` link opens its tab if it is not already open.
- Typed inputs, responses and unsaved settings edits are not saved.
- All windows of one origin share this storage, so the last one to change something wins.

### 3.11 Inherited module headers (added 2026-12-02)

- A module has its own headers, sent with every request of that module and of every module inside it, for all environments. Chosen over per-environment-name inheritance because module and environment names differ across the tree (for example `Dev` and `Dev Internal`), so name matching would often not match.
- Precedence, weakest to strongest: the outermost module, down to the module itself, then the environment, then the request. A later header replaces an earlier one of the same name, in any letter case. The same resolver serves the dashboard and `apiker_run`, and `{{variable}}` values are filled in as before.
- Header names must be HTTP tokens and values may not contain a line break; the server answers 400 otherwise. Updating a module without sending headers leaves them as they are; sending an empty list clears them.
- A **Headers** section in the module tab (second, after General) edits the module's own headers as "Name: value" lines and lists what the ancestors send, marking entries a nearer module replaces. Values are shown and stored as plain text. The agent tools still return ids and names only.
- Not done: a header cannot be turned off for one child without replacing it (set the same name to an empty value), and the environment dialog does not show module headers.

- The request body and the response body are Monaco editors (`CodeEditor.tsx`, main-thread only, no worker). The response one is read-only and highlights as JSON when the body parses, otherwise plain text; it grows with the content up to about half the window. Ctrl+Enter sends from the request body.

- `GET /api/apiker/events` is a server-sent stream that sends `connected` and then `changed` whenever the index file changes, checked once a second, so edits by another host count too. The page re-reads the tree about 300 ms after the last signal. Typed inputs and unsaved settings edits are not touched by a refresh.

### 3.12 Approval for non-read agent calls (added 2026-12-02)

A request whose method is not GET, HEAD or OPTIONS is queued in `approvals.json` beside the Apiker index (shared by every process through a lock file). `apiker_run` takes a `reason` (refused with `approval_required` without it), polls up to 50 s and refreshes a heartbeat; a request whose heartbeat is older than 15 s, or whose caller cancelled, expires and can no longer be approved. Approval is claimed once (`approved` -> `executing`). Routes: `GET /api/apiker/approvals`, `POST /api/apiker/approvals/{id}/approve|deny` (404 unknown, 409 already answered or stale). The `/events` stream also emits `approvals`. Headers are never stored in the queue. Dashboard: `ApprovalsDialog` opens by itself on a new request; the sidebar badge polls every 4 s.

#### 3.12.1 Auto-allow window

Approving with `?allowMinutes=N` (1-1440; the dialog offers 5, 15, 30, 60) records `moduleId -> expiresAt` in `auto-allow.json` (shared by every process, expired entries dropped on read). While a window is open, `ApikerApprovalGate` lets every method except DELETE through for that module without a queue entry or a reason; DELETE always queues, and approving a DELETE never opens a window. Routes: `GET /api/apiker/auto-allow`, `DELETE /api/apiker/auto-allow/{moduleId}`. Approvals now carry `moduleId`. Verified in the dashboard: approve a POST with 15 min, the next POST without a reason ran at once, Stop removed the window. Tests: 73 Apiker backend tests.

## 4. Known limits

- Operations are matched by operation id, or by `METHOD /path` when the document has none. Renaming that key in the document produces a new request id.
- Scheduled fetches check the host rules against the bound URL; redirects followed by the HTTP client are not checked again.

## 5. Verification

- Targeted backend tests for the binding, merge, failure, concurrency and scheduler rules, plus the repository convention tests.
- Browser run against a locally served document: bind, reimport after removing and adding an operation, a failing fetch, and saving a schedule, at 1640px and 390px widths.
- A scheduled run firing on its real timer was not observed; the scheduler is covered by a test that calls its due-run entry point.
- Folders: a stored 54-operation document imported into a temporary module produced the same 16 folders and counts as its tags; open folders survived a reload. Nested folders are covered by tests only, as that document has none.
- Module editing: move to another parent and to root, description kept, and a cycle refused. On the first run the dialog was still open 2.5 s after a save that had succeeded; later saves, including three moves, closed it within 0.3 s. The cause was not established.
- Commits: `a9488b5` and `f5c50d2` (binding), `7a60655` (folders, backend), `63b2595` (folders, module editing, import entry point, dashboard), `571b273` (indented JSON).
