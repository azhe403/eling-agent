# Dashboard and Desktop Parity

**Date:** 2026-12-27
**Scope:** `src/frontend/Eling.Dashboard` (Next.js) and `src/desktop/Eling.Desktop` (Avalonia)

The matrix was made by comparing the pages in the code and the backend routes they call.

## 1. Roles

- **Dashboard**: the operations console for people who use other agents and connect Eling as an MCP server.
- **Desktop**: Eling's own agentic chat client. It talks to a backend that may run on another machine, so everything it changes goes through the backend's API.

Target: every page of the dashboard is on the desktop too, which adds the chat.

## 2. Pages

| Page | Dashboard | Desktop | Missing on the desktop |
|---|---|---|---|
| Agentic chat, chat providers | no | yes | desktop only |
| Workspaces | yes | yes | |
| Codebase | yes | yes | |
| Memories | yes | yes | |
| Approvals | yes | yes | |
| Judge | yes | yes | |
| Tools | yes | yes | |
| Logs | yes | yes | |
| Commit Lease | yes | yes | |
| Shell | yes | yes | |
| Docs | yes | yes | links between docs |
| Databases | yes | partly | Redis keys, Elasticsearch, open tabs after a restart |
| Apiker | yes | partly | approvals, source order, conditions on headers, open tabs after a restart |
| Settings | yes | yes | |
| Audit Trail | yes | yes | |
| Shell Jobs | yes | yes | |
| Home | yes | yes | |
| Skills | yes | no | postponed |

## 3. Order of work

1. Databases: Redis keys and Elasticsearch
2. Apiker: approvals, source order and conditions on headers
3. Open tabs of Apiker and Databases after a restart, links between docs

Skills is postponed.

## 4. Where things are

- Dashboard pages: `src/frontend/Eling.Dashboard/src/app/dashboard/<page>`
- Desktop pages: `src/desktop/Eling.Desktop/Views/` and `ViewModels/`
- Tests: `*.test.tsx` next to the dashboard's code, `tests/Eling.Desktop.Tests/` for the desktop
- API: `src/backend/Eling.Backend/Endpoints/`
