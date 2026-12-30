# Apiker: shared tree expand/collapse state

Status: approved 2026-12-30.

## Intent

The Apiker playground tree keeps its expand/collapse position in each browser's `localStorage`, so
another browser, device or address starts from a different position. The position should live on the
server and follow changes live in every open client.

## Approaches

1. **Server state with its own SSE topic (chosen).** Clients follow each other within about a second,
   and only the tree state is re-read.
2. Server state read only when the page opens. Simpler, but open pages drift apart.
3. Server state on the existing `apiker` topic. Least code, but every click reloads the whole tree in
   every client.

## What is shared

| State | Meaning | Today's browser key |
|---|---|---|
| Collapsed modules | module ids that are closed (modules start open) | `collapsed-modules` |
| Open request folders | folder keys that are open | `folders` |
| Open scratchpad folders | folder paths that are open | `scratch-folders` |
| Scratchpad collapsed | the scratchpad root is closed | `scratch-collapsed` |

Stays in the browser: sidebar width, environment picks, the mobile drawer.

## Design

**Storage.** `tree-state.json` in the Apiker storage directory, written indented, separate from
module and request data. A missing or unreadable file means the default position; a read failure is
logged.

The Apiker storage directory is `<data-root>/apiker/` (on Linux by default
`~/.local/share/eling/apiker/`), outside any repository:

```
apiker/
├── apiker.json
├── config.json
├── presets.json
├── inputs.json
├── auto-allow.json
├── approvals.json
└── tree-state.json   <- new
```

**API.**

- `GET /api/apiker/tree-state` returns the four values.
- `PUT /api/apiker/tree-state` changes one node: `{ "section", "key", "open" }`. Sending one change
  instead of the whole set keeps two clients from overwriting each other's clicks. The last click on
  the same node wins.

**Live updates.** A new `apiker-tree` topic on `GET /api/events/stream`, derived from the file's
change token like the `apiker` topic, so writes from another host show up too. Its listener re-reads
only the tree state. The `apiker` topic does not include this file.

**Dashboard.** A click updates the tree immediately and then saves. A failed save shows the page's
usual error. The state is read on page load, on the `apiker-tree` signal and on stream reconnect.
The four browser keys are no longer read or written.

## Non-goals

- Migrating the position already stored in browsers: it is set again once.
- Removing entries of deleted nodes: they are ignored.
- A desktop client change: the desktop app keeps its current behaviour.

## Checks

- Backend tests: default when the file is missing, one change keeps the others, the change token
  moves only the `apiker-tree` topic.
- Dashboard tests: a click saves one change; a signal applies the new state without a tree reload.
- Manual: two browser windows on the dev dashboard follow each other.
