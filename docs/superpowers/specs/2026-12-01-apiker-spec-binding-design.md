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

- A **Base URL** button in the page header, left of the environment dropdown, opens a dialog for the module selected in the sidebar (named in the title). It replaces the earlier inline card. On narrow screens the button is icon-only. It is hidden when no module is selected.
- The dialog says which environment runs use, and from which ancestor when inherited. It lists the module's own environments with add, edit, set default and delete (with confirmation), each in a nested dialog. Inherited ones are edited on their owner.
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
