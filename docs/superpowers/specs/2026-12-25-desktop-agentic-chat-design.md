# Desktop Agentic Chat (design)

**Date:** 2026-12-25
**Status:** implemented
**Layers:** `Eling.Backend` (agent turn, tools, chat endpoints), `Eling.Desktop` (chat)

## Problem

The desktop chat has a tool loop, but does not behave like an agent the user can trust and steer:

1. Tools do not run in the chat's workspace. `workspace` only reaches the system prompt; the tools use the singleton `IFileSystemService`, whose root is the backend's own.
2. `shell`, `file_write`, `file_edit` and `file_delete` run with no confirmation.
3. There is no Stop button. A cancelled turn also leaves an assistant message whose tool calls have no results, which providers reject on the next send. Cutting history with `TakeLast(40)` can orphan tool messages the same way.
4. Tool calls and results are matched by order, not by id, and reopened history loses the arguments.
5. Reasoning is discarded, so long thinking looks like a hang.
6. Markdown is limited to fences and inline spans, and every delta rebuilds the whole row.
7. The turn stops after 25 tool calls with a canned message instead of an answer.

## Non-goals

Multi-provider selection (own design, 2026-12-13), sub-agents, plan/todo tool, attachments, dashboard chat.

## Wire contract

`POST /api/agent/chats/stream` body: `{ workspace, message, chatId?, approvalMode?, retry? }`.
`approvalMode` is `"ask"` (default, also for unknown or missing values) or `"auto"`.
`retry` (default false) says the message is the failed one the transcript still shows: it is not stored a second time, and the model continues after the tools that already ran.

SSE events, camelCase JSON:

| event | data |
|---|---|
| `started` | `{ chatId }` |
| `reasoning` | `{ delta }` |
| `delta` | `{ delta }` |
| `tool` | `{ id, name, arguments }` |
| `approval` | `{ approvalId, callId, name, arguments, reason }` |
| `approval_resolved` | `{ approvalId, callId, decision }` |
| `tool_result` | `{ id, name, output, isError, outcome, durationMs }` |
| `done` | `{ chatId, assistant, toolCalls }` |
| `failed` | `{ message }` |

Order for one call: `tool`, then optionally `approval` and `approval_resolved`, then `tool_result`. `id` equals `callId`.

`POST /api/agent/chats/{chatId}/approvals/{approvalId}` body `{ decision, note? }`, `decision` is `allow`, `allow_session` or `deny`. 204 on success, 400 for an unknown decision, 404 when the approval is unknown, already resolved or belongs to another chat.

**Stop** is closing the stream request. No separate endpoint.

`GET /api/agent/chats/{id}` messages: `{ role, text, toolName, toolCallId, toolCalls: [{ id, name, arguments }] | null, isError, outcome }`. New fields are additive.

`outcome` says how a tool call ended: `"ok"`, `"error"`, `"denied"` (the user, or a request that cannot ask) or `"stopped"` (the user stopped the turn). It is stored with the chat, and null on messages that are not tool results. `isError` is true for everything but `"ok"`. Tool messages stored before the field existed are reported as `"ok"` or `"error"` only. Clients use `outcome`, never the wording of the output.

## Rules

- **Workspace:** every file and shell tool in a turn resolves relative paths against, and is sandboxed to, that chat's workspace. A workspace that does not exist fails the turn clearly. The sandbox follows links: every existing part of a path is resolved, also a link whose target is missing, and a path that really leads outside is refused. A link that stays inside works, and so does a workspace that is itself a link. MCP clients keep their own rules. The tools use the stored chat's workspace; folder names that differ only in case are the same folder on Windows and macOS, not on Linux.
- **Approval (`ask`):** always required for `shell`, `db_query`, `file_write`, `file_edit`, `file_append`, `file_delete`, `directory_create`. Two tools decide by the call:
  - `memory_save` asks for scope `global`, for `project` and for a named ancestor project. A `project-local` save, the default, does not ask.
  - `codebase_index` asks while the workspace has no index. A refresh does not ask.
- A tool declares this itself and can look at the arguments; an undeclared tool requires approval, and so does a call whose arguments cannot be interpreted. The other read, search, recall and log tools do not ask.
- **Before asking:** arguments with a repeated or unknown name are returned to the model as an error, and so is a file path or shell directory outside the workspace. The reason of a file tool names the resolved target path.
- **`allow_session`** lasts for that chat in this backend process. It covers the tool, except:
  - `shell`: the exact command and working directory;
  - `db_query`: the exact connection, database and SQL;
  - `memory_save`: one scope and target project.
- **`auto`** runs without asking. It is chosen by the user in the UI, never by the model.
- **Deny** returns a tool result saying the user denied it (with the note), and the loop continues.
- The non-streaming routes cannot ask, so in `ask` mode a tool needing approval is returned as denied.
- **History:** every declared tool call always has a result. Stop and failure persist partial text and synthetic results for unanswered calls. Trimming never starts between a call and its result. Already damaged stored chats are repaired when building the request.
- **Stop and timeout** of a shell command also end its background children. A child that a finished command left running is not touched.
- **Delete** stops the chat's running and queued turns, waits for them, and then removes the file. A stopped turn cannot bring it back; an open stream ends with `failed`.
- **Limit:** 100 tool calls per turn, then one last model request without tools so the user gets a real answer.
