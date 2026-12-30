# Apiker: query parameters typed in the stored path

## Intent

Typing a query string in the stored path should turn into rows in the query parameters table. The shaping is done by the backend, per a setting. Changing the setting never rewrites stored data.

## Setting

`ApikerConfig.QueryInPath`: `keep` (default) or `fields`. Stored in the existing user-scope Apiker config; an old file without it reads as `keep`. `PUT /api/apiker/config` accepts it and rejects other values. A toggle on the dashboard Apiker page edits it.

## Path view

`POST /api/apiker/path-view` takes either `{ pathOrUrl }` or `{ path, params }` and returns `{ pathOrUrl, path, params }` under the current setting.

- `params`: one entry per query pair, in order: `{ name, value, isPlaceholder }`. `value` `{{key}}` sets `isPlaceholder`.
- `keep`: `path` is the full `pathOrUrl`.
- `fields`: `path` is `pathOrUrl` without the query string.
- `pathOrUrl`: the full text, composed from `path` and `params` when those were given. Pairs without `=` and existing encoding survive a round trip unchanged.
- The call stores nothing.

`PathOrUrl` in existing responses stays as it is: other clients read it. Saving keeps using the existing path endpoints with the full `pathOrUrl`.

## Dashboard behaviour

- On open, the path field and the table come from the path view of the stored path.
- While typing nothing is requested. On Enter or blur the draft goes to the path view and the table updates. It is a draft until Save.
- Enter still saves, as today, after the view has been applied.
- Literal rows: name and value are editable and a row can be removed; each edit recomposes the path draft through the path view. Their send checkbox is checked and disabled, since they are part of the path.
- Placeholder rows: unchanged (value and checkbox are tab inputs).
- Rows added with "Add a new param" stay tab inputs, as today.
- Send is unchanged: it uses the saved path.

## Refresh

Saving the setting raises the existing `apiker` SSE topic. Open pages re-read the config and the path view. An unsaved path draft is kept; the new shape applies to it after Save or Cancel.

## Out of scope

Desktop UI, MCP tools, sending an unsaved path draft.

## Approaches considered

- Client-side parsing only: smallest, but the owner wants the shaping on the server.
- Changing `PathOrUrl` in responses by setting: breaks other readers and risks saving a stripped path. Rejected.
- Separate path view (chosen): additive, nothing stored changes on read.
