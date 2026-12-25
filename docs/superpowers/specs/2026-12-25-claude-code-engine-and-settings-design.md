# Chat Providers, Claude Code Engine and Settings Redesign (design)

**Date:** 2026-12-25
**Status:** proposed
**Layers:** `Eling.Backend` (provider list, chat engine, permission endpoint), `Eling.Desktop` (Settings, chat)
**Builds on:** `2026-12-25-desktop-agentic-chat-design.md`, `2026-12-13-multi-provider-per-chat-design.md`

## Goal

Let the user keep several chat providers in one ordered list: add, edit, remove, reorder. A provider is either an OpenAI-compatible API or the Claude Code program the user installed and signed in to. Both use Eling's own cards, approvals and Stop. Reorganise Settings so the list has a clear home.

## Non-goals

- Proxying Claude tokens, or reading, storing or forwarding Claude credentials.
- A Claude sign-in inside Eling. The user signs in with the unmodified `claude` program.
- Reading another tool's Claude profile.
- OpenCode. It is postponed; the `kind` field leaves room for it.
- Automatic failover to the next provider. It could repeat work that already changed files, or bill another account unnoticed.
- The dashboard chat, and moving an existing chat between provider kinds.

## Providers

The approved multi-provider design (2026-12-13) stays the base for storage, migration, key handling, per-chat selection and routes. This design changes three things:

1. Each profile gets a `kind`: `api` or `claude-code`. A missing `kind` means `api`. `baseUrl`, `apiKey` and `modelsCached` apply to `api`; `programPath` applies to `claude-code`. Both have `name` and `model`.
2. **List order replaces the active profile.** The first enabled provider is the default for new chats. `activeProfileId` and the activate route are dropped, and "active profile" in the older design now means the first enabled one. The legacy `/api/agent/provider` routes read and write the first `api` profile, because their shape only fits that kind.
3. Each profile gets `enabled`, so a provider can be switched off without losing its settings.

New route: `PUT /api/agent/provider/profiles/order` with `{ "ids": [...] }`. It must list every profile exactly once; otherwise it returns 409 and the client reloads, so a stale client cannot drop a profile.

Several entries of the same kind are allowed, for example two API gateways, or Claude Code with two different models. All Claude Code entries share the user's one sign-in.

A chat remembers its provider and model. It can switch freely between `api` providers. After its first message it cannot switch between `api` and `claude-code`, because the two keep history in different places; the picker offers a new chat instead. If a chat's provider was removed or disabled, an `api` chat falls back to the first enabled `api` provider, and a `claude-code` chat asks the user to choose.

## Contract

Storage is a new file, `agent-providers.json`: `{ version, claudeCodeEnabled, profiles: [...] }`, in list order. The first load without it imports the legacy `agent-provider.json` as one `api` profile named `Default` and leaves the old file unchanged, so an older Eling process sharing the directory cannot overwrite the list. Writes go to a temporary file first, then replace the old one.

All routes are under `/api/agent/provider`.

| Method | Path | Body and result |
|---|---|---|
| GET | `/profiles` | Array of profiles, in order |
| POST | `/profiles` | `{ name, kind, baseUrl?, model?, apiKey?, programPath?, enabled? }`; appended; returns the profile |
| PUT | `/profiles/{id}` | `{ name?, baseUrl?, model?, apiKey?, programPath?, enabled? }`; omitted keeps, `""` clears `model` and `programPath`, empty `apiKey` keeps the key; `kind` cannot change |
| DELETE | `/profiles/{id}` | 204; the list may become empty |
| PUT | `/profiles/order` | `{ ids }`; returns the array; 409 unless `ids` holds every id once |
| POST | `/profiles/{id}/models` | `{ models }`, cached; for `claude-code` the aliases the CLI accepts |
| POST | `/profiles/{id}/test` | Optional unsaved values; `{ ok, message }` |
| GET | `/profiles/{id}/status` | `{ state, message, version?, path? }`; state is `ok`, `not_configured`, `not_installed`, `not_signed_in` or `error` |
| GET, PUT | `/settings` | `{ claudeCodeEnabled }` |

A profile is `{ id, name, kind, enabled, baseUrl, model, hasKey, programPath, modelsCached, isDefault }`. Unknown id: 404. Invalid value or duplicate name: 400 with a message. While `claudeCodeEnabled` is false, creating a `claude-code` profile returns 400 and an existing one counts as disabled.

`programPath` starts a program, so it must be an absolute path to an existing file named `claude` (`claude.exe` or `claude.cmd` on Windows). It is started directly, never through a shell.

Chat routes:

- The send and stream bodies gain optional `providerId` and `model`. Omitted keeps the chat's choice.
- `GET /api/agent/chats/{id}/selection` returns `{ providerId, model, kind, locked, missing }`. `locked` means the kind can no longer change; `missing` means the provider was removed or disabled.
- `PUT` on the same path takes `{ providerId, model }`; 409 when it would change the kind of a locked chat.
- The `failed` event gains an optional `code`: `no_provider`, `provider_missing`, `claude_not_installed`, `claude_not_signed_in`, `claude_usage_limit`.

The default approval mode for new chats is a desktop setting.

## Claude Code engine

`AgentTurnService` stays the engine for API providers. A second engine runs one `claude` process per turn and emits the same SSE events, so the desktop needs no second chat view. The provider's `kind` selects the engine. The chat also stores the Claude `session_id`.

Process:

- `claude -p --output-format stream-json --verbose --include-partial-messages --strict-mcp-config --mcp-config <file> --permission-prompt-tool mcp__eling__approve --permission-mode manual`, plus `--resume <session_id>` after the first turn and `--model` when set.
- Working directory is the chat's workspace. The user's message goes through stdin, not the command line, so other local users cannot read it in the process list.
- `CLAUDE*` session variables inherited from a parent Claude Code are removed. `ANTHROPIC_API_KEY` is removed too: Claude Code would use it instead of the user's sign-in, and bill it.

| Claude Code output | Eling event |
|---|---|
| `text_delta` | `delta` |
| `thinking_delta` | `reasoning` |
| `assistant` / `tool_use` | `tool` |
| `user` / `tool_result` | `tool_result` |
| permission request | `approval`, `approval_resolved` |
| `result` | `done`, or `failed` when `is_error` |

Unknown message types are ignored and logged by type only. The stream format has no documented stability promise, so parsing must tolerate extra and missing fields.

## Approvals

Eling serves the permission tool on a loopback MCP endpoint. Each turn gets a random secret, valid for that turn only, passed in a config file readable only by the user and deleted afterwards. A request carries `tool_name`, `input` and `tool_use_id`; it goes to `AgentApprovalBroker` with `tool_use_id` as the call id.

- Allow: `{"behavior":"allow","updatedInput":<input>}`. Deny: `{"behavior":"deny","message":<note>}`.
- Auto mode answers allow in the same endpoint, so both modes share one path. `bypassPermissions` is not used.
- "Allow for this chat" keeps the existing exact-match rule.
- Claude Code does not ask for reads inside the workspace, read-only shell commands, or starting a subagent. The UI must not claim that everything is asked.
- Allow rules in Claude settings files are applied before Eling is asked. The setting sources must be chosen so that a repository cannot silence the cards.
- Tools that need Claude Code's own interface, or that outlive the turn (questions, plan mode, scheduling, worktrees), are disabled.

## Stop and errors

Stop sends SIGINT, waits briefly, then kills the process group. On Windows the process tree is killed. A pending approval is resolved as stopped.

Not installed, not signed in, and usage limit reached each get their own message with the next step. `claude auth status` provides the sign-in state.

## Settings

Today one column holds every setting, all feedback appears in a single line below the last card, and Rename acts on a separately selected row. Replace it with a section list on the left and one section at a time:

| Section | Contents |
|---|---|
| Chat providers | Ordered list; each row shows name, kind, model and status. Add asks for the kind first. Editing opens inside the row. Default approval mode below the list |
| Instances | List with Test, Rename and Remove on each row; add form |
| App | Close to tray, notifications |
| Logs | File format |

- Feedback appears beside the control that caused it.
- Reorder by dragging, or with Move up and Move down on each row, so the keyboard works too. The order is saved at once; the first enabled row is marked Default.
- Simple choices apply at once. Provider fields keep Save, because they are validated together.
- Provider and log settings belong to the active instance; the section names that instance. App settings belong to this desktop.
- A chat with no usable provider links straight to Chat providers.

## Evidence

Checked on Linux with Claude Code 2.1.358 and a stub permission server:

- Text, thinking and tool input stream incrementally.
- A command does not run before the external answer; a denial note reaches the model.
- `--resume` keeps the conversation, also after SIGINT or SIGTERM during a running command, and the child command is gone afterwards.
- Without a sign-in, `claude auth status` exits 1 with `loggedIn: false`, and a turn exits 1.
- An HTTP permission endpoint with an `Authorization` header works, and an approval answered after 330 seconds is still honoured with the per-server `timeout` and `CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT` both raised to 24 hours. Longer waits are not tested.

Still to check: Windows and macOS, prompt through stdin, and which `--setting-sources` value keeps `CLAUDE.md` while ignoring allow rules.

## Release condition

Anthropic's terms do not let third parties offer claude.ai sign-in or route subscription credentials. This design does neither, but the current terms must be reviewed before the engine ships to other Eling users. Until then the Claude Code kind is hidden behind `claudeCodeEnabled`, which is off by default and switched on at the bottom of Chat providers.

## Order of work

1. Provider list in the backend: storage, migration, order, per-chat selection.
2. Settings redesign with the provider list, and the provider and model pickers in chat.
3. Claude Code engine with approvals, Stop and resume.
4. Tests against a stub `claude`, then one manual run with a real account.
