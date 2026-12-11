# Agentic Skill Sources & Skill Store Design Specification

- **Date:** 2026-11-24 (revised 2026-11-25; skill store added 2026-12-10)
- **Status:** Approved by the user (2026-12-10)
- **Target Projects:** `Eling.Core`, `Eling.Backend`, `tests/Eling.Core.Tests`, `tests/Eling.Backend.Tests`, `src/frontend/Eling.Dashboard`
- **Extends:** `docs/superpowers/specs/2026-10-22-skill-management-design.md`. The storage/index architecture, the ownership invariant, and the MCP tool conventions stay as written there. This spec adds **local agentic skill sources** and a **remote skill store** on top.

---

## 1. Overview & Scope

Skill instructions reach the agent through several independent agentic tools on this machine. OpenCode loads `~/.config/opencode/skills/{name}/SKILL.md`, Claude Code loads `~/.claude/skills/{name}/SKILL.md`, and Eling indexes only its own catalog `~/.agents/skills/{name}/SKILL.md`. A concrete consequence: `dotnet-publish-staging` exists only under OpenCode's folder, so the agent can use it but `skill_get`, `skill_list`, `skill_search`, `recall`'s skills block, and the `/dashboard/skills` page are all blind to it. `~/.config/opencode` is even listed in `ElingPaths.DefaultExcludedRoots`, so it is deliberately never seen as plain code either.

On 2026-12-10 the user added a **skill store**: `skill_search` must also cover skills that live in remote repositories, so an agent can find a skill before using it, read it, and install it. A store is a user-configured list of skill repositories (GitHub/GitLab), and an installed store skill lands in the catalog as `external` with a store tag/category — it is installed, never adopted, because ownership stays with the outside source.

### 1.1 In scope (this phase)

- Structural discovery of local agentic skill sources: any shallow `skills` directory under the user home (`~/<agent>/skills`, `~/.config/<agent>/skills`) holding folders with `SKILL.md`
- Indexing every discovered skill as `origin = 'external'` with provenance `source.upstream = <source key>`, `source.tracked = true`
- `source_root` provenance so a sourced row resolves after a restart
- Source-aware `body_path` resolution shared by read, list-paths, missing detection, adopt, and restore
- Name-collision namespacing so every sourced skill stays visible
- Read and adopt as the only capabilities on locally sourced-external rows; delete and edit refused
- Multi-root catalog watcher and SSE refresh
- Skill store: configured remote repositories, explicit refresh, store indexing, search/read via `skill_search`/`skill_get`
- `skill_install` (copy into the catalog as external with a store tag) and `skill_store_sync` MCP tools
- Source filter on `skill_search`; dashboard source badges, independent origin/source filters, and a Store section
- Schema migration for existing `skill-index.db` files

### 1.2 Out of scope (explicitly)

- No second writable catalog and no sync/import button. Snapshot import was considered and rejected (§8)
- No mutation of any agentic tool's config or skill files, no skill enable/disable on their side, no loading or unloading of skills for those agents
- No change to `~/.agents/skills` as the Eling catalog, and no new scope tiers (skills stay machine-global)
- No unrestricted web search, marketplace crawling, publishing, or cloud sync. Remote access happens only through the user-configured store repository list (§4)
- No in-place update of an installed store skill in v1: reinstall means delete-to-trash then install again
- Store content is never executed, auto-loaded, or trusted: it is read and copied as data
- No other external agent targets beyond what structural discovery finds locally

### 1.3 Anti-goals

- A second copy of `dotnet-publish-staging` under `~/.agents/skills` that can drift from the original
- Eling writing frontmatter (`id`, `createdAt`, `updatedAt`, `source`) into a SKILL.md owned by an agentic tool
- An agentic skill silently overwriting or shadowing an existing Eling-managed skill of the same name
- Any delete or edit path being usable on a sourced-external row
- A store skill being auto-executed, silently overwriting a local skill on install, or being adopted into Eling ownership
- Fetching any URL that is not in the configured store repository list

---

## 2. Architecture & Components

### 2.1 New and edited files

Indicative layout; exact new type names are builder decisions (§10).

```
Eling.Core/Scope/
  SkillCatalogPaths.cs              (edit) source-root discovery + resolution helpers
  ElingPaths.cs                     (edit) ~/.config/opencode stays excluded as plain code
Eling.Core/Skill/
  SkillSource.cs                    (edit) upstream = <source key> or store:<repoKey>
  Scanning/SkillCatalogScanner.cs    (edit) multi-root scan, collision namespacing
  Scanning/SkillScanFailure.cs       (edit) reason names the winning source
  Storage/SqliteSkillIndex.cs        (edit) source columns + migration, source round-trip
  Storage/FileSystemSkillStorage.cs  (edit) install copy path (catalog only)
  Serialization/SkillFileFormat.cs   (edit) source survives install/rescan
Eling.Backend/
  SkillCatalogDirWatcher.cs         (edit) watch every discovered root
  Endpoints/SkillEndpoints.cs       (edit) store repository/refresh/install routes
  Mcp/Tools/SkillWriteTool.cs       (edit) skill_install
  Mcp/Tools/SkillTools.cs           (edit) skill_store_sync (or a new store tool file)
  Mcp/ToolCatalog.cs                (edit) register skill_install, skill_store_sync
src/frontend/Eling.Dashboard/src/app/dashboard/skills/
  SkillsList.tsx                    (edit) source filter, store results
  SkillCard.tsx                     (edit) source/store badge
  SkillDetailPanel.tsx              (edit) install action; adopt hidden for store rows
  StorePanel.tsx                    (new)  repository list, refresh, snapshot age
```

### 2.2 Layers

| Layer | Knows about | Does not know |
|---|---|---|
| `SkillCatalogScanner` | source roots, SKILL.md parsing, collision policy | SQL details, UI, network |
| `SqliteSkillIndex` | rows, FTS, provenance columns | filesystem roots, network |
| `ISkillService` | ownership rules, adopt/install orchestration | transport |
| `SkillCatalogDirWatcher` | filesystem roots | index, DB, UI |
| `SkillEndpoints` | REST DTOs | storage details |
| Store service (new) | configured repositories, git fetch | dashboard, MCP transport |
| Dashboard components | REST payloads | filesystem, git |

### 2.3 Verified constraints in the current code and on this machine

- `SkillCatalogPaths.CatalogDirectory` resolves to `~/.agents` (override `ELING_SKILLS_DIR`); `SkillsDirectory`, `TrashDirectory`, and `SkillFolder(name)` are all derived from it. `SkillCatalogScanner` takes one `catalogRoot` in its constructor; `FileSystemSkillStorage` and `SkillCatalogDirWatcher` also assume that single root.
- The `skills` table has `name TEXT NOT NULL UNIQUE`, `body_path TEXT NOT NULL` (documented as relative to `~/.agents`), `origin`, `trashed_at`, timestamps — and **no source columns**. `Skill.Source` exists as `SkillSource(upstream, tracked)`, but `SqliteSkillIndex`'s row mapper always passes `source: null`, so provenance is currently lost on read.
- Existing ownership invariant: `external` rows are read-only except delete-to-trash and `skill_adopt`. Both carve-outs are unsafe for a tool-owned file: trash would move the original out of its folder, and adopt rewrites frontmatter in place.
- The scanner already handles non-kebab folder names by taking the display name from frontmatter and keeping the real location in `body_path` (`TryRelaxFolderNameAsync`). OpenCode has such folders (e.g. `_skills__skills__engineering__tdd`), so this path is reused rather than reinvented.
- Real name collisions exist between the catalog and agentic folders (`code-review`, `grilling`, `git-guardrails-claude-code`, `wizard`, `setup-pre-commit`, among others). Because the index has `UNIQUE(name)`, both cannot be stored under the same name.
- Local discovery result (2026-11-25): `~/.config/opencode/skills` and `~/.claude/skills` exist and contain flat `{name}/SKILL.md` folders. Checked and absent: `~/.config/openchamber/skills`, `~/.codex/skills`, `~/.gemini/skills`, `~/.copilot/skills`, `~/.junie/skills`, `~/.ai/skills`, `~/.opencode/skills`. A source is indexed only when its root exists; an absent root is never created.
- Repo workflow constraints: the pre-commit hook runs the full backend suite; use `ttl_seconds: 1800` for commit leases. With the 4427 frontend dev server running, verify TypeScript with `pnpm --filter eling-dashboard exec tsc --noEmit`, never `pnpm build`. Backend under `dotnet watch` must be built to a separate output directory.

### 2.4 Read-only and adoption rules

- All existing mutating service paths continue to refuse `origin = 'external'`.
- **Delete is refused for every sourced-external row**, with a clear message naming the owning source. A trash move would remove the original from the tool's folder, so it is never offered. Unsourced external rows in `~/.agents` keep today's delete-to-trash behavior.
- `skill_adopt` refuses rows whose provenance is a store repository (§4): they are installed, never adopted.
- `skill_adopt` on a locally sourced-external row does **not** rewrite the tool's file. It copies the skill folder into `~/.agents/skills/{indexName}/`, writes Eling frontmatter there, flips that new row to `origin = 'eling'` while preserving `source.upstream` for provenance, and leaves the original on disk. The sourced row is removed from the index by the adopt; on the next scan it reappears as external and, because the adopted catalog row now holds that name, receives a namespaced name (§3.4). The user-facing result is one editable Eling skill and an untouched original, both still visible. `skill_adopt` for unsourced external skills keeps its existing in-place semantics.

### 2.5 Watcher and realtime

Extend `SkillCatalogDirWatcher` (rather than adding another near-identical watcher service) to watch the catalog plus every discovered source root, and publish through the existing `SkillChangeTopics` SSE path, so the dashboard refreshes when a tool's folder changes. Eling never creates a source root — no `Directory.CreateDirectory` on any of those paths. A root absent at startup is registered as not-yet-present and discovered on the next scan (startup/manual/catalog-watcher-triggered); there is no periodic root-existence timer in v1.

---

## 3. Data Model & Storage

### 3.1 Discovery and classification

- **Dynamic source discovery:** a candidate source root is any shallow `skills` directory under the user home — `~/<agent>/skills` or `~/.config/<agent>/skills` — that actually contains at least one immediate child directory holding a `SKILL.md`. The `<agent>` path segment becomes the source key (kebab-case normalized) and provenance `upstream`. No allowlist of agents, no hardcoded layouts, no deep or arbitrary-folder sweeps, and never create a folder. `~/.agents/skills` is excluded because it is the catalog.
- **Dynamic skill discovery:** inside each discovered root, every `{name}/SKILL.md` folder is indexed at scan time (startup, manual rescan, or watcher-triggered). There is no skill-name allowlist; additions and removals by the owning tool are reflected on the next scan.
- **Classification is purely positional:** anything under `~/.agents/skills` is **managed** (Eling's catalog); anything outside it — including every discovered source root — is an **external skill**, regardless of its name. The catalog's existing `origin` marker (`eling`/`external`) still governs file-level ownership inside `~/.agents`; this change does not alter that.
- An optional `ELING_EXTRA_SKILL_ROOTS` environment variable may add explicit local roots for tests or unusual layouts; it still never creates them. No machine-specific path or username is hardcoded.

`SkillSource(upstream, tracked)` stays the public provenance shape. The Eling catalog root keeps an empty upstream string; a sourced row uses `upstream = <source key>` and `tracked = true`.

Local inventory snapshot (2026-11-25/12-10 — illustrative, not a contract to maintain by hand):

| Source | Root | Present | Examples |
| :-- | :-- | :-- | :-- |
| `opencode` | `~/.config/opencode/skills` | yes | `dotnet-publish-staging`, `csharp-async`, `migrate-dotnet9-to-dotnet10`, and flattened folders such as `_skills__skills__engineering__tdd` whose frontmatter `name` is `tdd` |
| `claude` | `~/.claude/skills` | yes | `paseo`, `paseo-advisor`, `paseo-committee`, `paseo-handoff`, `paseo-help`, `paseo-plugin` |
| any other `~/<agent>/skills` or `~/.config/<agent>/skills` | discovered by shape | n/a | none currently found; a root qualifies only if it holds `SKILL.md` folders |

The authoritative list at any moment is whatever `skill_list` filtered by source (and the dashboard source filter) shows.

### 3.2 Index schema and provenance

Add three idempotent columns to `skills`: `source_upstream TEXT NOT NULL DEFAULT ''`, `source_tracked INTEGER NOT NULL DEFAULT 0`, and `source_root TEXT NULL` (the absolute path of the source root; the index is machine-local, so no portability requirement applies). They are metadata only, not FTS-indexed; the FTS5 external-content table stays unchanged. Add a forward-only, idempotent migration for existing `skill-index.db` files (a fresh open creates the schema lazily; a legacy DB must gain the columns without data loss). Do not rewrite the canonical SKILL.md of any origin to store this.

Fix the `SqliteSkillIndex` row mapper to populate `Skill.Source` from the new columns so provenance survives a round-trip, and expose `source` on the read DTOs returned by `skill_get`/`skill_list`/`skill_search`. Columns holding `''`/`0` map to `source: null`, so an unsourced catalog row keeps today's wire contract and gets no source badge; only a sourced row emits `{ upstream, tracked }`.

### 3.3 Path resolution

`body_path` stays relative, but resolves against a base chosen by `source_upstream`: empty means `SkillCatalogPaths.SkillsDirectory`; a discovered key resolves through the `source_root` stored with the row; a store key resolves through the store cache root. A stale or unknown root has no resolver and is treated as absent (its rows are skipped during missing detection rather than deleted). For a folder whose name is not kebab-case, the real relative location stays in `body_path` and the frontmatter `name` is the display identity. One resolver is shared by read, list-paths, missing detection, adopt, restore, and install — no caller may do `Path.Combine(catalogRoot, bodyPath)` itself.

For a namespaced row (§3.4) the index `name` is the namespaced form while `body_path` still points at the original folder; all by-name lookups (`skill_get`, `skill_adopt`, `skill_install`) use the index name.

### 3.4 Identity and name collisions

Generalize the scan to walk an ordered list of roots: the Eling catalog first, then each present agentic source in deterministic order, then store repositories. Keep `SkillCatalogScanner`'s existing single-root constructor/behavior as the default so current DI and tests do not break; add an overload that accepts the source list.

No folder is dropped just because its name is taken. Maintain a global set of claimed names, seeded from the catalog root (active and trashed rows, any origin). For each sourced folder, take the validated frontmatter/folder name as the base; if claimed, append `-<sourceKey>`; if still claimed, append `-<sourceKey>-2`, `-<sourceKey>-3`, and so on in deterministic order until free. The result must stay valid kebab-case within the 128-character limit; otherwise record a `SkillScanFailure`. The original frontmatter `name` remains the human display name, with the source badge making the origin explicit. Never overwrite a row from another root. For store rows the source key is `store-<repoKey>`.

Missing detection resolves `body_path` via the same resolver and skips sources whose root is absent or unresolvable (an unmounted tool folder is not evidence that its skills were deleted).

---

## 4. Skill Store (Remote Repositories)

**Repository configuration.** A user-level list of entries `{ key, url, ref?, pathFilter?, enabled }`, where `key` is a kebab-case label (e.g. `official`), `url` is an https git URL, `ref` is an optional branch/tag (default remote HEAD), and `pathFilter` optionally narrows to a subfolder. The list is managed from the dashboard Store section; no repository is hardcoded, and no URL outside this list is ever fetched.

**Fetch and refresh.** `skill_store_sync` (MCP) or the dashboard refresh button fetches each enabled repository into a cache directory under the Eling data root, records the repo URL, the resolved commit sha, and `fetchedAt`, then rescans. It uses the machine's existing git credentials and never stores or logs them. Refresh is explicit: `skill_search` performs no network I/O and reports the snapshot age instead. A failed fetch keeps the previous snapshot and reports the failure; it never deletes cached rows.

**Indexing.** Every folder containing a `SKILL.md` inside a fetched repository is indexed into the same `skills` table as `origin = 'external'` with `source_upstream = store:<repoKey>` and `source_root` pointing at the cache location (§3.2). A store tag/category (`skill-store`, plus the repo key) is derived from that provenance, so store skills are identifiable in lists, search results, recall's skills block, and the dashboard without rewriting upstream files. Name collisions follow §3.4.

**Read.** `skill_get` on a store row returns the SKILL.md body from the cache with store provenance attached, exactly like any other external read.

**Install.** `skill_install(name)` copies the cached skill folder into `~/.agents/skills/{name}` verbatim, then writes the copy's frontmatter `source: { upstream: "store:<repoKey>", tracked: true }` and adds the `skill-store` tag; origin stays `external` and the installed row is picked up by the local scan. The frontmatter record keeps store provenance alive across rescans. Install refuses when the name is already occupied (no silent namespacing for an explicit action) and never overwrites. It is a creation in the catalog, not a mutation of an existing external skill.

**No adopt.** `skill_adopt` refuses rows carrying store provenance: store skills are installed, not adopted, because their ownership stays with the outside source (user decision 2026-12-10).

**Safety.** Repository content is untrusted data: never executed or auto-loaded. Install validates kebab-case names, refuses paths escaping the skill folder, skips folders without a readable SKILL.md, and caps file count and total size per skill. Fetching is read-only against the remote (no push, no PR creation).

---

## 5. API Surface

### 5.1 MCP tools

| Tool | Change |
|---|---|
| `skill_search` | gains an optional source filter: `all` (default), `local`, `store`, or a specific repo key |
| `skill_list` | returns `source` per row |
| `skill_get` | returns `source`; resolves store rows from the cache |
| `skill_install` | **new** — install a store skill into the catalog as external |
| `skill_store_sync` | **new** — fetch configured repositories and rescan |
| `skill_adopt` | now refuses store-provenance rows |
| `skill_delete` | now refuses locally sourced-external rows |

`ToolCatalog` is updated for the two new tools, and the convention tests that keep the catalog in sync must pass.

### 5.2 REST endpoints

Indicative; exact route names are builder decisions within this shape.

| Route | Purpose |
|---|---|
| `GET /api/skills/store/repositories` | list configured repositories with snapshot age |
| `POST /api/skills/store/repositories` | add a repository entry |
| `PUT /api/skills/store/repositories/{key}` | enable/disable or edit an entry |
| `DELETE /api/skills/store/repositories/{key}` | remove an entry (cached snapshot may be kept or dropped explicitly) |
| `POST /api/skills/store/refresh` | refresh all enabled repositories |
| `POST /api/skills/{name}/install` | install a store skill into the catalog |
| `GET /api/skills?source=...` | existing list, extended with the independent source filter |

The existing `origin = all/eling/external` filter stays; source is a second, orthogonal dimension (an OpenCode skill is `external`, and so are many catalog skills).

---

## 6. Dashboard

- Source badge (e.g. `opencode`, `claude`, `store:<repoKey>`) on sourced rows, following the master-detail layout conventions.
- Source filter control next to the existing origin filter, not replacing it.
- Store section: repository list (add/remove/enable), refresh button, snapshot age, and search results with an install action.
- Sourced-external rows expose only read/adopt; store rows expose read/install and never adopt. Delete/edit are visibly unavailable with the reason from §2.4.
- Folders that fail to index (unparseable frontmatter, missing SKILL.md, invalid namespaced name) are reported through the existing rescan failure list; the page itself shows only indexed rows.

---

## 7. Test Strategy

- Structural discovery of shallow `skills` roots: a newly added agent folder is picked up; a non-skill-shaped folder is ignored.
- Multi-source indexing including a non-kebab folder; display name vs index name.
- Provenance and absolute source root written and read back; `null` for catalog rows.
- Collision with both an Eling-owned and an unsourced catalog row produces `-opencode`/`-claude`/`-2` names while the original stays visible.
- Absent source roots cause no false "missing" removals and are never created; unknown `source_upstream` values are skipped.
- Schema migration on a legacy `skill-index.db`.
- Read-only and delete-refusal guards; adopt copy-and-shadow leaves the original untouched.
- Watcher/SSE refresh for each present root.
- Dashboard source badge, independent origin/source filters, rescan-failure reporting.
- Store: configured-list-only fetching (an unlisted URL is never touched); refresh caches a commit sha and survives a failed fetch; store rows indexed as external with `store:<repoKey>` provenance and a store tag; `skill_search` source filter returns store hits with no network call; `skill_install` copies into the catalog as external, writes source frontmatter and the tag, refuses an occupied name, and survives a rescan; `skill_adopt` refuses store rows; path-escape and oversized-folder refusals; no execution of repository content.

---

## 8. Approaches Considered

### 8.1 Local agentic sources

| # | Approach | Tradeoff | Verdict |
| :-- | :-- | :-- | :-- |
| A | **Registered local sources scanned into the same index.** Index each present root as `external` with provenance and source-qualified paths; reuse one scan pass, one watcher family, one MCP surface, one dashboard page. | Deepest change: path resolution, index schema, scanner, watcher, DTOs, UI. | **Picked.** Keeps each tool authoritative and live with no duplication. |
| B | **One-way import/snapshot.** Copy agentic SKILL.md files into `~/.agents/skills/`. | Smallest diff. But it goes stale when the owning tool edits a skill, needs re-import, and leaves two copies that can drift. | Rejected — drift is exactly the problem being solved. |
| C | **Repoint the catalog root at one tool's folder.** | Would make Eling write into that tool's tree and remove `~/.agents` skills from the catalog. | Rejected — destroys the existing catalog and the ownership boundary. |
| D | **UI-only overlay** that reads agentic folders live and merges them into the dashboard list. | No index or tool changes. But `skill_search`, `skill_get`, and `recall` stay blind. | Rejected — breaks parity between dashboard and MCP surface. |

### 8.2 Skill store

| # | Approach | Tradeoff | Verdict |
| :-- | :-- | :-- | :-- |
| E | **Configured repository list**, fetched on demand, indexed in the same table. | Deterministic, no API token, respects rate limits, user controls what is fetched. | **Picked** (user, 2026-12-10). |
| F | **Global GitHub/GitLab search.** | Needs an API token, hits rate limits, fetches arbitrary URLs. | Rejected. |
| G | **Install into a private cache only.** | Keeps the catalog clean, but installed skills would be invisible to the agent's normal skill surfaces. | Rejected — user wants installs in the catalog as external with a store tag. |

---

## 9. Constraints & Non-Goals Recap

These are decisions already made; do not re-litigate them during planning.

- One catalog plus N locally present agentic source roots in one index — not import/snapshot and not a second catalog.
- Both sources and skills are discovered dynamically by skill-like folder shape — no locked agent list and no skill-name allowlist. Only roots already present are used; never create, download, or sync a root.
- Location decides classification: `~/.agents/skills` is managed; everything outside it is an external skill, with the source key as provenance only.
- `source.upstream = <source key>`, `source.tracked = true`; provenance is metadata persisted in new columns; unsourced rows stay `source: null`.
- Both skills stay visible on a name collision: sourced rows receive a deterministic `-<sourceKey>`, `-<sourceKey>-2`, … index name; the original display name and provenance survive.
- Locally sourced-external rows support read and adopt only — no edit, rename, or delete. Adoption copies into the catalog rather than rewriting the tool's file.
- One watcher service watches all roots; no new background service and no periodic root timer.
- Skill store: remote repositories come only from a user-configured list; search covers them; actions are search + read + install, never adopt.
- Installed store skills live in `~/.agents/skills` as `external`, tagged `skill-store` (plus the repo key), with `source: { upstream: "store:<repoKey>", tracked: true }` written into the installed copy so provenance survives rescans.
- The design doc lives with the other specs under `docs/superpowers/specs/`.

---

## 10. What's Left to the Builder

Exact class and method names, the source-registry representation, DI registration sites, the migration implementation, the store cache layout and git invocation, concrete file paths for tests, and the precise UI component/call-site changes are builder decisions. Keep them consistent with the existing skill subsystem, the repo's convention tests, and this house spec format. If a detail turns out to be impossible without changing one of the §9 decisions, stop and report it rather than working around it.
