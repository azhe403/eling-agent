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
| Docs | yes | no | list, read, relations, reindex, promote |
| Databases | yes | partly | editing connections, SQL completion, SQL files, Elasticsearch, Redis keys |
| Apiker | yes | partly | scratchpad, curl import, approvals, source order, duplicate, rename, detach and revert of a request, headers |
| Settings | yes | partly | backup and restore, updating Eling |
| Audit Trail | yes | partly | suggestions in the filters, details of a change |
| Shell Jobs | yes | partly | live log |
| Home | yes | no | statistics |
| Skills | yes | no | postponed |

## 3. Order of work

1. ~~Shell and Commit Lease~~ (done)
2. Docs
3. Databases, in stages
4. Apiker
5. Settings: backup and restore, updating Eling
6. Audit Trail: filter suggestions and change details
7. Shell Jobs: live log
8. Home

Skills is postponed.

## 4. Where things are

- Dashboard pages: `src/frontend/Eling.Dashboard/src/app/dashboard/<page>`
- Desktop pages: `src/desktop/Eling.Desktop/Views/` and `ViewModels/`
- Tests: `*.test.tsx` next to the dashboard's code, `tests/Eling.Desktop.Tests/` for the desktop
- API: `src/backend/Eling.Backend/Endpoints/`
