# Local Agentic Skill Sources — Technical Design Spec

Date: 2026-11-24 (revised 2026-11-25)
Status: Draft for review
Ownership: External — `docs/superpowers/specs/`, alongside the other design specs, per user instruction 2026-11-25.
Scope: `Eling.Core` (Skill path model, index schema, scanner) · `Eling.Backend` (DI, catalog watcher, MCP tool DTOs) · `Eling.Dashboard` (Skills page source badge/filter).

This is an amendment to the canonical skill-management spec `docs/superpowers/specs/2026-10-22-skill-management-design.md`. Where they conflict, this document wins for locally present agentic skill sources only; every other behavior stays as in the canonical spec.

---

## 1. Intent and why

Skill instructions reach the agent through several independent agentic tools on this machine. OpenCode loads `~/.config/opencode/skills/{name}/SKILL.md`, Claude Code loads `~/.claude/skills/{name}/SKILL.md`, and Eling indexes only its own universal catalog `~/.agents/skills/{name}/SKILL.md`. A concrete consequence: `dotnet-publish-staging` exists only under OpenCode's folder, so the agent can use it but `skill_get`, `skill_list`, `skill_search`, `recall`'s skills block, and the `/dashboard/skills` page are all blind to it. `~/.config/opencode` is even listed in `ElingPaths.DefaultExcludedRoots`, so it is deliberately never seen as plain code either.

The user asked for external skills with a `source`, generalized on 2026-11-25 from "OpenCode only" to "all agentic tools, limited to what is on this PC for now", with **read-only plus adoption** as the only capabilities. The goal is to make each locally present agentic skill folder a first-class read-only external source: its skills become `origin = 'external'` rows carrying provenance `source.upstream = <source key>` (e.g. `opencode`, `claude`), visible everywhere Eling surfaces skills, while the owning tool's folder stays the single source of truth. No copying into the Eling catalog except by explicit adoption, no duplicate catalog, no writes into an agentic tool's files.

---

## 2. Goals, non-goals, anti-goals

Goals:

1. Discover and index every locally present agentic skill source as `origin = 'external'` with `source.upstream = <source key>` and `source.tracked = true`.
2. Surface these rows in `skill_list`, `skill_search`, `skill_get`, `recall`'s skills block, and the Skills dashboard page, with the source visible to the user.
3. Keep each source folder authoritative and live: rescan and file changes refresh the index and the dashboard over SSE.
4. Provide exactly two capabilities on sourced-external rows: **read** and **adopt**. No edit, rename, or delete.
5. Give explicit, safe answers for name collisions and adoption when a skill comes from an agentic source.
6. Keep every sourced skill visible even when its name already exists in the catalog, by giving the indexed row a deterministic namespaced name.

Non-goals:

- No second writable catalog and no sync/import button. Snapshot import was considered and rejected (see §4).
- No mutation of any agentic tool's config or skill files, no skill enable/disable on their side, no loading or unloading of skills for those agents.
- No change to `~/.agents/skills` as the Eling-managed catalog, and no new scope tiers (skills stay machine-global).
- No remote source, download, or cloud sync in v1. "All agentic" means: structural discovery of local skill-shaped folders under the user home, indexed wherever such a folder already exists.

Anti-goals (things that would make this a failure even if it "works"):

- A second copy of `dotnet-publish-staging` under `~/.agents/skills` that can drift from the original.
- Eling writing frontmatter (`id`, `createdAt`, `updatedAt`, `source`) into a SKILL.md owned by an agentic tool.
- An agentic skill silently overwriting or shadowing an existing Eling-managed skill of the same name.
- Any delete or edit path being usable on a sourced-external row.

---

## 3. Constraints verified in the current code and on this machine

- `SkillCatalogPaths.CatalogDirectory` resolves to `~/.agents` (override `ELING_SKILLS_DIR`); `SkillsDirectory`, `TrashDirectory`, and `SkillFolder(name)` are all derived from it. `SkillCatalogScanner` takes one `catalogRoot` in its constructor; `FileSystemSkillStorage` and `SkillCatalogDirWatcher` also assume that single root.
- The `skills` table has `name TEXT NOT NULL UNIQUE`, `body_path TEXT NOT NULL` (documented as relative to `~/.agents`), `origin`, `trashed_at`, timestamps — and **no source columns**. `Skill.Source` exists as `SkillSource(upstream, tracked)`, but `SqliteSkillIndex`'s row mapper always passes `source: null`, so provenance is currently lost on read. Adding a column therefore also means fixing that round-trip to expose `source` in DTOs.
- Existing ownership invariant: `external` rows are read-only except delete-to-trash and `skill_adopt`. Both carve-outs are unsafe for a tool-owned file: trash would move the original out of its folder, and adopt rewrites frontmatter in place. The new rule narrows this further to read + adopt only for sourced rows.
- The scanner already handles non-kebab folder names by taking the display name from frontmatter and keeping the real location in `body_path` (`TryRelaxFolderNameAsync`). OpenCode has such folders (e.g. `_skills__skills__engineering__tdd`), so this path must be reused rather than reinvented.
- Real name collisions exist between the catalog and agentic folders (`code-review`, `grilling`, `git-guardrails-claude-code`, `wizard`, `setup-pre-commit`, among others). Because the index has `UNIQUE(name)`, both cannot be stored under the same name; the sourced row gets a namespaced index name instead.
- Local discovery result (2026-11-25): `~/.config/opencode/skills` and `~/.claude/skills` exist and contain flat `{name}/SKILL.md` folders. Checked and absent: `~/.config/openchamber/skills`, `~/.codex/skills`, `~/.gemini/skills`, `~/.copilot/skills`, `~/.junie/skills`, `~/.ai/skills`, `~/.opencode/skills`. A source is indexed only when its root exists; an absent root is never created.
- Repo workflow constraints: the pre-commit hook runs the full backend suite; use `ttl_seconds: 1800` for commit leases. With the 4427 frontend dev server running, verify TypeScript with `pnpm --filter eling-dashboard exec tsc --noEmit`, never `pnpm build`. Backend under `dotnet watch` must be built to a separate output directory.

### 3.1 Recognized external skills — discovered by skill format, fully dynamic

Decision (user clarification 2026-11-25): **scan any local agent folder whose content has skill format. Neither the agent list nor the skill list is locked.**

- **Dynamic source discovery:** a candidate source root is any shallow `skills` directory under the user home — `~/<agent>/skills` or `~/.config/<agent>/skills` — that actually contains at least one immediate child directory holding a `SKILL.md`. The `<agent>` path segment becomes the source key (kebab-case normalized) and the provenance `upstream` value. No allowlist of agents, no hardcoded layouts, no deep or arbitrary-folder sweeps, and never create a folder. `~/.agents/skills` is excluded because it is the managed catalog.
- **Dynamic skill discovery:** inside each discovered root, every `{name}/SKILL.md` folder is indexed at scan time (startup, manual rescan, or watcher-triggered). There is no skill-name allowlist; additions and removals by the owning tool are reflected on the next scan.
- **Classification is purely positional:** anything under `~/.agents/skills` is **managed** (Eling's canonical catalog); anything outside it — including every discovered source root — is an **external skill**, regardless of its name. This is a location rule, not a content rule. The catalog's existing `origin` marker (`eling`/`external`) still governs file-level ownership inside `~/.agents`; this change does not alter that.

Local inventory snapshot (2026-11-25 — illustrative, not a contract to maintain by hand):

| Source | Root | Present | Examples |
| :-- | :-- | :-- | :-- |
| `opencode` | `~/.config/opencode/skills` | yes | `dotnet-publish-staging`, `csharp-async`, `migrate-dotnet9-to-dotnet10`, and flattened folders such as `_skills__skills__engineering__tdd` whose frontmatter `name` is `tdd` |
| `claude` | `~/.claude/skills` | yes | `paseo`, `paseo-advisor`, `paseo-committee`, `paseo-handoff`, `paseo-help`, `paseo-plugin` |
| any other `~/<agent>/skills` or `~/.config/<agent>/skills` | discovered by shape | n/a | none currently found; a root qualifies only if it holds `SKILL.md` folders |

The authoritative list at any moment is whatever `skill_list` filtered by source (and the dashboard source filter) shows. The table above explains what "recognized" means, not a fixed inventory.

---

## 4. Approaches considered

| # | Approach | Tradeoff | Verdict |
| :-- | :-- | :-- | :-- |
| A | **Registered local sources scanned into the same index.** Add a registry of agentic source descriptors; index each present root as `external` with provenance and source-qualified paths. Reuse one scan pass, one watcher family, one set of MCP tools and one dashboard page. | Deepest change: path resolution, index schema, scanner, watcher, DTOs, UI. | **Picked.** Keeps each tool authoritative and live with no duplication. |
| B | **One-way import/snapshot.** A tool plus dashboard action copies agentic SKILL.md files into `~/.agents/skills/`. | Smallest diff; reuses the single-root machinery as-is. But the result goes stale the moment the owning tool edits a skill, needs re-import, and leaves two copies that can drift. | Rejected — drift is exactly the problem being solved. |
| C | **Repoint the catalog root at one tool's folder.** | Would make Eling write into that tool's tree and remove `~/.agents` skills from the catalog. | Rejected — destroys the existing catalog and the ownership boundary. |
| D | **UI-only overlay** that reads agentic folders live and merges them into the dashboard list. | No index or tool changes. But `skill_search`, `skill_get`, and `recall` stay blind, so agent-side recall cannot find these skills. | Rejected — breaks parity between dashboard and MCP surface. |

---

## 5. Design

### 5.1 Source discovery and paths

Discover source roots structurally at scan time: enumerate shallow `skills` directories under the user home — `~/<agent>/skills` and `~/.config/<agent>/skills` — excluding `~/.agents/skills` because it is the managed catalog, and accept a candidate only when it contains at least one immediate child directory holding a `SKILL.md`. The `<agent>` path segment becomes the source key (kebab-case normalized) and the display label. There is no static list of agents and no skill-name allowlist. Candidate roots are never created, downloaded, or swept beyond that shallow shape. An optional `ELING_EXTRA_SKILL_ROOTS` environment variable may add explicit local roots for tests or unusual layouts; it still never creates them. No machine-specific path or username is hardcoded.

Keep `SkillSource(upstream, tracked)` as the public provenance shape. The Eling catalog root keeps an empty upstream string — absence of provenance means "the canonical catalog". A sourced row uses `upstream = <source key>` and `tracked = true`.

**Classification invariant (user, 2026-11-25):** origin is decided by location, not by a hardcoded tool list — `~/.agents/skills` is the only canonical catalog, and any skill folder Eling reads from outside it is `external`. The source key is provenance metadata naming which local folder a skill came from; it is not a gate that decides whether the skill counts as external.

### 5.2 Index schema and provenance

Add three idempotent columns to `skills`: `source_upstream TEXT NOT NULL DEFAULT ''`, `source_tracked INTEGER NOT NULL DEFAULT 0`, and `source_root TEXT NULL` (a home-relative path to the discovered root, so a sourced row can be resolved after a restart without a locked registry). They are metadata only, not FTS-indexed; the FTS5 external-content table stays unchanged. Add a forward-only, idempotent migration for existing `skill-index.db` files (a fresh open currently creates the schema lazily; a legacy DB must gain the columns without data loss). Do not rewrite the canonical SKILL.md of any origin to store this.

`body_path` stays relative, but is now resolved against a base chosen by `source_upstream`: empty means `SkillCatalogPaths.SkillsDirectory`; a discovered key resolves through the home-relative `source_root` stored with the row. A stale or unknown root has no resolver and must be treated as absent (skip its rows during missing detection rather than deleting them). For a folder whose name is not kebab-case, keep the real relative location in `body_path` exactly as the relaxed external indexing already does, and use the frontmatter `name` as the display identity. Centralize this in one path resolver used by read, list-paths, missing-detection, adopt, and restore — no caller may do `Path.Combine(catalogRoot, bodyPath)` itself.

For a namespaced row (§5.3), the index `name` is the namespaced form while `body_path` still points at the original source folder; this mirrors the existing relaxed external indexing, where the display name and the real filesystem location are deliberately separate. All by-name lookups (`skill_get`, `skill_adopt`) use the index name.

Fix the `SqliteSkillIndex` row mapper to populate `Skill.Source` from the new columns so provenance survives a round-trip, and expose `source` on the read DTOs returned by `skill_get`/`skill_list`/`skill_search`. **Call (builder need not re-decide):** columns holding `''`/`0` map to `source: null`, so an unsourced catalog row keeps today's wire contract and does not get a source badge; only a sourced row emits `{ upstream, tracked }`.

### 5.3 Scanner and collision policy

Generalize the scan to walk an ordered list of roots: the Eling catalog first, then each present agentic source in deterministic registry order. Keep `SkillCatalogScanner`'s existing single-root constructor/behavior as the default so current DI and tests do not break; add an overload that accepts the source list.

**Collision rule (user decision 2026-11-24/25 — both skills stay visible):** no folder is dropped just because its name is taken. Maintain a global set of claimed names, seeded from the catalog root (active and trashed rows, any origin). For each sourced folder, take the validated frontmatter/folder name as the base; if that name is claimed, append `-<sourceKey>`; if that is claimed too, append `-<sourceKey>-2`, `-<sourceKey>-3`, and so on in deterministic ordinal order until free. The resulting index name must still be valid kebab-case and within the 128-character limit; if not, record a `SkillScanFailure` instead of creating a row. The original frontmatter `name` remains the human display name on the card, with the source badge making the origin explicit. Never overwrite a row from another root — namespacing is the only collision resolution. All by-name MCP lookups use the index name, so `code-review-opencode` and `code-review-claude` are how an agent fetches those copies while `code-review` still fetches the catalog copy.

Missing detection must resolve `body_path` via the same source-aware resolver, and must skip sources whose root directory is absent or unresolvable (an unmounted tool folder is not evidence that its skills were deleted).

### 5.4 Read-only and adoption — the only two capabilities

- All existing mutating service paths continue to refuse `origin = 'external'`.
- **Delete is refused for every sourced-external row**, with a clear message naming the owning source. A trash move would remove the original from the tool's folder, so it is never offered. Unsourced external rows in `~/.agents` keep today's delete-to-trash behavior.
- `skill_adopt` on a sourced-external row does **not** rewrite the tool's file. Instead it copies the skill folder into `~/.agents/skills/{indexName}/`, writes Eling frontmatter there, flips that new row to `origin = 'eling'` while preserving `source.upstream` for provenance, and leaves the original row on disk. The existing sourced row is removed from the index by the adopt; on the next scan it reappears as external and, because the adopted catalog row now holds that name, receives a namespaced name under §5.3. The user-facing result is one editable Eling skill and an untouched original, both still visible. `skill_adopt` for unsourced external skills keeps its existing in-place semantics.

### 5.5 Watcher and realtime

Extend `SkillCatalogDirWatcher` (rather than adding another near-identical watcher service) to watch the catalog plus every present source root, and publish through the existing `SkillChangeTopics` SSE path, so the dashboard refreshes when a tool's folder changes. **Call:** Eling never creates a source root — no `Directory.CreateDirectory` on any of those paths, because that would mutate an agentic tool's config tree against a non-goal. A root absent at startup is registered as not-yet-present and discovered on the next scan (startup/manual/catalog-watcher-triggered); there is no periodic root-existence timer in v1.

### 5.6 MCP and dashboard surface

No new MCP tool is needed; ToolCatalog stays unchanged. `skill_list`, `skill_search`, `skill_get`, and the recall skills block return the source so an agent can tell where a skill lives. The Skills page shows a source badge (e.g. `opencode`, `claude`) on sourced rows and offers a source filter (`all` / `managed` / one entry per discovered source), following the repo's master-detail layout conventions. **Call:** source is a SECOND, independent filter dimension alongside the existing `origin = all/eling/external` filter — add a separate query parameter and control rather than replacing origin; the two are orthogonal (a sourced skill is `external`, and so are many catalog skills). Sourced-external rows expose only read/adopt actions, with delete/edit visibly unavailable and the reason from §5.4. Add the source badge/filter to the existing card and detail-panel components and their tests. **Call:** folders that fail to index (unparseable frontmatter, missing SKILL.md, invalid namespaced name) are reported through the existing rescan failure list; the Skills page itself shows only indexed rows.

### 5.7 Tests

Cover: structural discovery of shallow `skills` roots (including a newly added agent folder and a non-skill-shaped folder that must be ignored); multi-source indexing including a non-kebab folder; provenance and home-relative source root written and read back (and `null` for catalog rows); collision with both an Eling-owned and an unsourced catalog row producing `-opencode`/`-claude` and `-2` names while the original stays visible; display name vs index name; absent source roots not causing false "missing" removals and never being created; unknown `source_upstream` values being skipped; schema migration on a legacy `skill-index.db`; read-only and delete-refusal guards; adopt copy-and-shadow leaving the original untouched; watcher/SSE refresh for each present root; dashboard source badge, independent origin/source filters, and rescan-failure reporting.

---

## 6. Decisions made here (do not re-litigate during planning)

- One canonical catalog plus N locally present agentic source roots in one index — not import/snapshot and not a second catalog (§4).
- Both sources and skills are discovered dynamically by skill-like folder shape — no locked agent list and no skill-name allowlist (§3.1). Only roots already present on this machine are used; never create, download, or sync a root (§5.1, §5.5).
- Location decides classification: `~/.agents/skills` is managed; everything outside it is an external skill, with the source key as provenance only (§3.1, §5.1).
- `source.upstream = <source key>`, `source.tracked = true`; provenance is index-only metadata persisted in new columns; unsourced rows stay `source: null` (§5.1–5.2).
- Both skills stay visible on a name collision: sourced rows receive a deterministic `-<sourceKey>`, `-<sourceKey>-2`, … index name; the original display name and provenance survive (§5.3).
- Sourced-external rows support read and adopt ONLY — no edit, rename, or delete (§5.4).
- Adoption copies into the catalog rather than rewriting the tool's file (§5.4).
- One watcher service watches all roots; no new background service and no periodic root timer (§5.5).
- No new MCP tool; source is exposed on existing read surfaces and is a separate filter from origin (§5.6).
- Design doc lives with the other specs under `docs/superpowers/specs/` (external), per the user's 2026-11-25 instruction.

## 7. Left to the builder

Exact class and method names, the source-registry representation, DI registration sites, the migration implementation, concrete file paths for tests, and the precise UI component/call-site changes are builder decisions. Keep them consistent with the existing skill subsystem, the repo's convention tests, and the house spec. If a detail here turns out to be impossible without changing one of the §6 decisions, stop and report it rather than working around it.
