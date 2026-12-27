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
- The dashboard chat.

## Providers

The approved multi-provider design (2026-12-13) stays the base for storage, migration, key handling, per-chat selection and routes. This design changes three things:

1. Each profile gets a `kind`: `api` or `claude-code`. A missing `kind` means `api`. `baseUrl`, `apiKey` and `modelsCached` apply to `api`; `programPath` applies to `claude-code`. Both have `name` and `model`.
2. **List order replaces the active profile.** The first enabled provider is the default for new chats. `activeProfileId` and the activate route are dropped, and "active profile" in the older design now means the first enabled one. The legacy `/api/agent/provider` routes read and write the first `api` profile, because their shape only fits that kind.
3. Each profile gets `enabled`, so a provider can be switched off without losing its settings.

New route: `PUT /api/agent/provider/profiles/order` with `{ "ids": [...] }`. It must list every profile exactly once; otherwise it returns 409 and the client reloads, so a stale client cannot drop a profile.

Several entries of the same kind are allowed, for example two API gateways, or Claude Code with two different models. All Claude Code entries share the user's one sign-in.

A chat remembers its provider and model. It can switch to any other provider at any time, also between `api` and `claude-code`; see [Changing the provider](#changing-the-provider). If a chat's provider was removed or disabled, an `api` chat falls back to the first enabled `api` provider, and a `claude-code` chat asks the user to choose.

## Contract

Storage is a new file, `agent-providers.json`: `{ version, revision, profiles: [...] }`, in list order. The first load without it imports the legacy `agent-provider.json` as one `api` profile named `Default` and leaves the old file unchanged, so an older Eling process sharing the directory cannot overwrite the list. Writes go to a temporary file first, then replace the old one. A process holds `agent-providers.json.lock` from reading to saving, also during the import, and raises `revision` with every save, so two Eling processes cannot lose each other's changes. When the lock is not free within 3 seconds, the change fails with a clear error.

All routes are under `/api/agent/provider`.

| Method | Path | Body and result |
|---|---|---|
| GET | `/profiles` | Array of profiles, in order; an error with the repair text while the file is damaged |
| POST | `/profiles` | `{ name, kind, baseUrl?, model?, apiKey?, programPath?, enabled? }`; appended; returns the profile |
| PUT | `/profiles/{id}` | `{ name?, baseUrl?, model?, apiKey?, programPath?, enabled? }`; omitted keeps, `""` clears `model` and `programPath`, empty `apiKey` keeps the key, unless scheme, host or port of `baseUrl` change: then the stored key is removed and `hasKey` becomes false; `kind` cannot change |
| DELETE | `/profiles/{id}` | 204; the list may become empty |
| PUT | `/profiles/order` | `{ ids }`; returns the array; 409 unless `ids` holds every id once |
| POST | `/profiles/{id}/models` | `{ models }`, cached; for `claude-code` the aliases the CLI accepts |
| POST | `/profiles/{id}/test` | Optional unsaved values; `{ ok, message }`. The stored key is used only for the scheme, host and port it was stored with; for another address the message asks for the key again |
| GET | `/profiles/{id}/status` | `{ state, message, version?, path? }`; state is `ok`, `not_configured`, `not_installed`, `not_signed_in` or `error` |

Installing Claude Code happens on the machine the backend runs on, so it works the same for a remote instance:

| Method | Path | Result |
|---|---|---|
| POST | `/claude-code/install` | 202 with the install state; starts Anthropic's official installer, or returns the running one; takes no input; 400 without an enabled Claude Code provider; 415 without `Content-Type: application/json`, which a web page cannot send without a preflight |
| GET | `/claude-code/install` | `{ state, message, output }`; state is `idle`, `running`, `succeeded` or `failed`; `output` is the last part of the installer's text |

The commands are fixed. Linux and macOS: `curl -fsSL https://claude.ai/install.sh`, run with `bash`. Windows: PowerShell with `https://claude.ai/install.ps1`, stopping at the first error. The script is saved to a private folder first and only runs after a complete download, with a closed input and the same cleaned environment as a turn. When `bash` or `curl` is missing, the state is `failed` and the message names it.

A backend runs one installation at a time, for at most 10 minutes. The time limit and closing the backend end the installer with its children; a child that outlives the installer is ended too. `succeeded` needs exit code 0 and a program that the search finds afterwards; otherwise the message says where it was expected. `output` holds at most 8000 characters, without colours and control characters, and with the home folder as `~`. The log gets only state, duration and exit code. The state is not kept across a restart.

Signing in stays outside Eling, in a terminal on that machine.

A profile is `{ id, name, kind, enabled, baseUrl, model, hasKey, programPath, modelsCached, isDefault }`. Unknown id: 404. Invalid value or duplicate name: 400 with a message.

`programPath` starts a program, so it must be an absolute path to an existing file named `claude` (`claude.exe` or `claude.cmd` on Windows). It is started directly, never through a shell.

An empty `programPath` means automatic: the backend looks in the absolute entries of `PATH`, then in `~/.local/bin`. It skips `node_modules/.bin`, files without an execute bit, and, for a chat, everything inside its workspace, also through links. `status` returns the path it found, or `not_installed`. A `programPath` that is set but unusable is also `not_installed`, without falling back to the search. Status of an `api` profile makes no network call: `ok` when `baseUrl` is set, otherwise `not_configured`.

Chat routes:

- The send and stream bodies gain optional `providerId` and `model`. Omitted keeps the chat's choice.
- `GET /api/agent/chats/{id}/selection` returns `{ providerId, model, kind, missing, usedClaudeCode }`. `missing` means the provider was removed or disabled; `usedClaudeCode` means Claude Code keeps its own copy of messages.
- `PUT` on the same path takes `{ providerId, model }`.
- The `started` event carries `notice` when another provider than before runs the turn.
- The `context` event `{ usedTokens, maxTokens, outputTokens, outputMs }` follows each answer of the model. `maxTokens` is null while the size is not known. The selection returns the last `usedTokens` as `contextTokens`, only for the provider and model that reported it.
- A profile and the answer of `/models` carry `contextSizes`, tokens per model name. API sizes come from the provider's model list, Claude Code sizes from the end of a run and from `/models`, which asks the program with `set_model` and `get_context_usage` control requests. These send nothing to a model. They run one after another, because Claude Code mixes up requests that arrive together.
- The models of Claude Code are its short names together with the list it gives for `initialize`, without the ones it refuses for the account. `modelLabels` has the version each name stood for at that moment, such as "Opus 5.6" for `opus`; the empty name is the default model. It is null until the models were loaded, and when Claude Code does not answer, what was known stays.
- `manualContextSizes` of an API profile holds the sizes the user entered. In an update it replaces all entered sizes, and null keeps them. They come before the reported ones and are already part of `contextSizes`.
- `hiddenModels` holds the models that chats do not offer. In an update it replaces all of them, and null keeps them. A hidden model keeps working where it is already chosen, and the backend does not refuse it.
- `estimatedContextSizes` holds likely sizes from the public list of models.dev for models without a known size. They are never part of `contextSizes` or `maxTokens`, and clients mark them with `~`. The backend asks for them when it loads the models of an API provider that is not on a local network. The list is kept in `model-context-sizes.json` for a week. A size counts only when at least 80% of the listed offers of a model are within 10% of the most common one.
- The `failed` event gains an optional `code`: `no_provider`, `provider_missing`, `claude_not_installed`, `claude_not_signed_in`, `claude_usage_limit`.

The default approval mode for new chats is a desktop setting.

## Claude Code engine

`AgentTurnService` stays the engine for API providers. A second engine runs one `claude` process per turn and emits the same SSE events, so the desktop needs no second chat view. The provider's `kind` selects the engine. The chat also stores the Claude `session_id`.

Process:

- `claude -p --output-format stream-json --verbose --include-partial-messages --strict-mcp-config --mcp-config <file> --permission-prompt-tool mcp__eling__approve --permission-mode manual`, plus `--resume <session_id>` after the first turn and `--model` when set.
- Working directory is the chat's workspace. The user's message goes through stdin, not the command line, so other local users cannot read it in the process list.
- `CLAUDE*` session variables inherited from a parent Claude Code are removed. `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN` and `ANTHROPIC_BASE_URL` are removed too: Claude Code would use them instead of the user's sign-in, and bill them.
- `CLAUDE_CODE_DISABLE_AUTO_MEMORY=1` keeps Claude Code from using its own memory folder outside the workspace. Eling supplies the memories.
- If the session no longer exists, a new one starts, and the answer begins with a paragraph that says so. The streamed text, the `done` event and the stored history all contain it.

| Claude Code output | Eling event |
|---|---|
| `text_delta` | `delta` |
| `thinking_delta` | `reasoning` |
| `assistant` / `tool_use` | `tool` |
| `user` / `tool_result` | `tool_result` |
| permission request | `approval`, `approval_resolved` |
| `result` | `done`, or `failed` when `is_error` |

Unknown message types are ignored and logged by type only. The stream format has no documented stability promise, so parsing must tolerate extra and missing fields.

### Changing the provider

Eling stores every message whoever answers, so an `api` provider simply gets the stored history, with a note that it does not have the tools of Claude Code. The Claude Code session only holds the turns it ran. The chat stores the index of the first message the session is missing, set when an `api` turn starts and cleared when Claude Code answers. The next Claude Code turn puts the missing messages in front of the new one, as a marked record of at most 100,000 characters; the oldest are left out first. A lost session is handled the same way, from the first message.

The change is stored as a system message (`Continued with <name>`), which the chat shows and no provider receives. That the new provider gets the earlier messages is expected, so the picker shows no warning. Eling never moves a started chat to another kind on its own.

## Approvals

Eling serves the permission tool on a loopback MCP endpoint. Each turn gets a random secret, valid for that turn only, passed in a config file readable only by the user and deleted afterwards. A request carries `tool_name`, `input` and `tool_use_id`; it goes to `AgentApprovalBroker` with `tool_use_id` as the call id.

- Allow: `{"behavior":"allow","updatedInput":<input>}`. Deny: `{"behavior":"deny","message":<note>}`.
- Auto mode answers allow in the same endpoint, so both modes share one path. `bypassPermissions` is not used.
- "Allow for this chat" keeps the existing exact-match rule. For Bash, the `description` is left out of the comparison, because the model words it differently each time.
- Claude Code does not ask for reads inside the workspace, read-only shell commands, or starting a subagent. The UI must not claim that everything is asked.
- `--setting-sources ""` is always passed, so no user, project or local settings file is read. With `project`, a hook in the repository's `.claude/settings.json` ran without any question. Allow rules in such files would also be applied before Eling is asked.
- That option also stops Claude Code from reading `CLAUDE.md`. Eling reads the workspace's own `CLAUDE.md`, or `AGENTS.md` when there is none, and passes it with the recalled memories through `--append-system-prompt-file`.
- `--tools` lists what is available: Bash, Read, Edit, Write, NotebookEdit, Glob, Grep, WebSearch, WebFetch and Task. Tools that need Claude Code's own interface, or that outlive the turn (questions, plan mode, scheduling, worktrees), are left out.

## Stop and errors

Stop sends SIGINT, waits briefly, then kills the process group. On Windows the process tree is killed. A pending approval is resolved as stopped.

Claude Code records a call that was running at Stop as rejected by the user, and the model then believes that nothing happened. So when a turn was stopped or failed while a call was running, the next message to Claude Code starts with a note from Eling: the call may have run partly, and the state must be checked. The note is repeated until the model has answered, and it is neither shown nor stored as the user's message. A call that still waited for approval needs no note.

The private files of a turn lie in a folder whose lock file the backend holds while the turn runs. At startup, folders with a free lock are leftovers: their processes are ended and the files deleted. On Linux every process of a turn carries a marker, which is checked again right before each kill; the process group is only ended while a member carries it.

Not installed, not signed in, and usage limit reached each get their own message with the next step. `claude auth status` provides the sign-in state.

## Settings

Today one column holds every setting, all feedback appears in a single line below the last card, and Rename acts on a separately selected row. Replace it with a section list on the left and one section at a time:

| Section | Contents |
|---|---|
| Chat providers | Ordered list; each entry shows name, kind and status. Add asks for the kind first. The form of the selected provider is beside the list, and below it in a narrow window; it shows the known models with their context sizes. Unsaved changes stay when another provider is selected. The list and the form scroll on their own |
| Approvals | Default approval mode for new chats |
| Instances | List with Test, Rename and Remove on each row; add form |
| App | Close to tray, notifications |
| Logs | File format |

- Feedback appears beside the control that caused it.
- Reorder by dragging, or with Move up and Move down on each row, so the keyboard works too. The order is saved at once; the first enabled row is marked Default.
- Simple choices apply at once. Provider fields keep Save, because they are validated together; Save and Test are below them. The models under it, with the chosen one, the hidden ones and the entered sizes, are saved at once, one save at a time. A new provider shows them after its first save.
- Provider and log settings belong to the active instance; the section names that instance. App settings belong to this desktop.
- A chat with no usable provider links straight to Chat providers.
- The provider and model pickers in the chat header are plain drop-downs. The model list holds the provider's cached models without the hidden ones, its preferred model and the chat's current one, sorted by name; a provider without a preferred model also offers "Default model". A missing list is loaded when the drop-down opens, never at startup, and "Refresh models" loads it again. Only Settings accepts typed names, because some endpoints have no list: its search box narrows the model list and offers to use a name that is not in it. The list there can be sorted by name or context size and filtered by hidden models.
- A Claude Code row that is not installed offers Install on every instance, unless a program path is set. The desktop follows the installation while Settings is open. For a backend without the install route the row shows the official commands with Copy.
- A Claude Code row that is not signed in offers Sign in when the instance is This PC or has a loopback address. It opens the user's own terminal with `claude auth login`; Eling reads nothing from it and checks the status again when its window becomes active. Otherwise, and when no terminal opens, the row shows the command with Copy.
- The sign-in terminal starts without `CLAUDE*` variables, `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN` and `ANTHROPIC_BASE_URL`, so it does not land in the profile of the tool that started the desktop. A backend with a deliberate `CLAUDE_CONFIG_DIR` needs a sign-in with that variable set, in the user's own terminal.
- System notifications are opt-in and work on Windows, Linux (the session bus service `org.freedesktop.Notifications`) and macOS (`osascript`).

## Evidence

Checked on Linux with Claude Code 2.1.358 and a stub permission server:

- Text, thinking and tool input stream incrementally.
- A command does not run before the external answer; a denial note reaches the model.
- `--resume` keeps the conversation, also after SIGINT or SIGTERM during a running command, and the child command is gone afterwards.
- Without a sign-in, `claude auth status` exits 1 with `loggedIn: false`, and a turn exits 1.
- An HTTP permission endpoint with an `Authorization` header works, and an approval answered after 330 seconds is still honoured with the per-server `timeout` and `CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT` both raised to 24 hours. Longer waits are not tested.
- The message arrives through stdin. With `--strict-mcp-config`, a server in the repository's `.mcp.json` is not started.

Still to check: Windows and macOS.

## Release condition

Anthropic's terms do not let third parties offer claude.ai sign-in or route subscription credentials. This design does neither, but the current terms must be reviewed before the engine ships to other Eling users. There is no separate switch for Claude Code: it is used only when the user adds a provider of that kind, and each provider can be turned off.

## Order of work

1. Provider list in the backend: storage, migration, order, per-chat selection.
2. Settings redesign with the provider list, and the provider and model pickers in chat.
3. Claude Code engine with approvals, Stop and resume.
4. Tests against a stub `claude`, then one manual run with a real account.
