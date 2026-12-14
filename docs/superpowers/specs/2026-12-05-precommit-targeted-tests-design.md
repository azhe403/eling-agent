# Pre-commit targeted tests design

## Intent

Reduce pre-commit verification time by running only the C# tests related to staged changes, while keeping the existing safety model: no hook bypass, one layer per commit, compile checks, and full-layer fallback for global build changes.

The requested strategy is **Targeted by filename**, extended with folder and type-prefix heuristics. `FULL_CHECK=1` remains the explicit full-suite path. This changes `.husky/pre-commit`; pre-push behavior is not changed.

## Goals

- Derive the test selection dynamically from `git diff --cached`, with no copy or snapshot of the source tree.
- Build a union of targeted test filters from staged C# changes.
- Run only matching C# test classes in the affected test project, in the working tree.
- Keep compiling the affected project/test project so syntax and reference errors still fail.
- Fall back to the full layer suite only for global build/test infrastructure changes.
- Keep docs-only commits fast.
- Keep frontend behavior unchanged: frontend lint + typecheck still run when frontend files change.

## Non-goals

- No Roslyn dependency graph.
- No change to one-layer-per-commit policy.
- No change to no-bypass policy.
- No pre-push rewrite.
- No attempt to infer tests from comments, strings, or prose.
- No source-tree copy or snapshot: the hook tests the working tree in place.

## Layer triggers

Tests run only for the layer whose files changed:

- `src/backend/Eling.Core/**` or `tests/Eling.Core.Tests/**` -> core tests.
- `src/backend/Eling.Backend/**` or `tests/Eling.Backend.Tests/**` -> API tests.
- `src/desktop/**` or `tests/Eling.Desktop.Tests/**` -> desktop tests.
- `src/frontend/**` -> frontend lint + typecheck.
- Global build/config files -> every C# layer with no filter.

A backend change does not run core tests, and a desktop change does not run backend or core tests: Core tests cannot observe Backend code, so running them for a Backend change only adds unrelated failure modes. `FULL_CHECK=1` remains the way to run everything.

## Related test mapping

Related tests are found in the same C# test project as the changed layer. For a changed source `X.cs`:

1. Exact `XTests.cs` anywhere in the test project (with class `XTests` and at least one `[Fact]`/`[Theory]`).
2. Interface convention: `IX` also maps to `XTests`.
3. Mirrored folder: test files under `tests/<Project>.Tests/<same folder as the source>`, walking up parent folders until one has tests.
4. CamelCase token: every token of the type name (at least 3 characters) that has `<Token>*Tests.cs`, e.g. `RenameSkillRequest` and `SkillFileFormat` -> `Skill*Tests`.

A staged test `.cs` file maps to its own class only when the file still exists in the tree, declares that class, and contains a `[Fact]` or `[Theory]`. Multiple matching classes are OR-combined in a VSTest filter, and multiple staged changes are OR-combined.

Matching is intentionally conservative, but it never falls back to the full suite for a source file: a file with no related test runs the layer's convention tests instead (the source still compiles, and whole-tree convention tests still run). Global changes (`.slnx`, `Directory.Build.*`, `Directory.Packages.props`, project files, `*.props`, `*.targets`, package manifests, hook files, and hook scripts) keep the full-layer fallback. Convention tests are always OR-added to targeted runs (`ConventionTests`, plus `ToolCatalogTests` and `ElasticsearchWriteVerbSweepTests` for the API layer). `FULL_CHECK=1` is the only path that runs everything.

## Execution

`.husky/pre-commit` reads the staged paths from `git diff --cached --name-only -z`, maps them to related test classes, and runs the resulting VSTest filters in the working tree. Nothing is copied and the index is not modified.

The hook takes a short-lived lock only to keep two hook runs out of the same warm build roots (`.bin-hook-core`, `.bin-hook-api`, `.bin-hook`); if the lock is busy after 10 seconds it uses disposable per-pid roots instead. Warm roots make repeated commits incremental.

Because the working tree is shared, uncommitted work from another session can still fail a commit's build or tests. That is the accepted trade-off of running in place; `FULL_CHECK=1` is unaffected.

## Verification

Shell regression tests cover the mapping helpers:

- `scripts/tests/test-affected-test-filter.sh` - mapping, fallback, global files, layer triggers.
- `scripts/tests/test-api-test-filter.sh` - API filter grouping and `DashboardLifecycleTests` exclusion.

An end-to-end run of `.husky/pre-commit` against the staged change confirms the generated `dotnet test` filters.

## Approaches considered

- **Targeted by filename** (chosen): cheap, deterministic, derived from the staged paths; may miss indirect tests, so unmapped files get convention tests.
- **Staged test files only**: safest reduction, but does not speed up the common source-only change.
- **Dependency graph**: most accurate, but too heavy and fragile for a pre-commit hook.
- **Snapshot of the index**: isolates from unrelated WIP, but copies the source tree; rejected by the user.
