# Pre-commit targeted tests plan

> **Note (2026-12-14):** the earlier snapshot/index-export steps in this plan are
> superseded. The final hook is purely dynamic: it maps `git diff --cached`
> paths to related test classes and runs them in the working tree, with no copy
> of the source tree. See the spec for the final design.

**Goal:** run only the C# tests related to staged changes in the pre-commit hook.

**Spec:** docs/superpowers/specs/2026-12-05-precommit-targeted-tests-design.md

## Tasks

### Task 1: Add shell test

- [x] Add a shell test for the affected-test mapping helper.

### Task 2: Implement helper

- [x] Implement the mapping helper and full-layer fallback rules.

### Task 3: Wire hook

- [x] Wire `.husky/pre-commit` to use the helper.

### Task 4: Smoke verify

- [x] Run docs-only and changed-file smoke paths, then report.

## Implementation notes

### Files

- Create: `scripts/hooks/affected-test-filter.sh`
- Create: `scripts/tests/test-affected-test-filter.sh`
- Modify: `.husky/pre-commit`

### Helper interface

The helper receives staged C# paths on stdin. It prints:

```text
FILTER core <filter-or-full>
FILTER api <filter-or-full>
FILTER desktop <filter-or-full>
SKIP core
SKIP api
SKIP desktop
```

Rules:

- No input: skip all C# layers.
- Global infrastructure: `Directory.Build*`, `Eling.slnx`, `mise.toml`, `*.csproj`, `tests/**`, `.husky/**`, `scripts/**` force full for every touched C# layer.
- `Eling.Core` source: map matching test files in `tests/Eling.Core.Tests`.
- `Eling.Backend` source: map matching test files in `tests/Eling.Backend.Tests`; also force Core fallback/full when Backend source changed.
- `Eling.Desktop` source: map matching test files in `tests/Eling.Desktop.Tests`; also force Api/Core full when Desktop source changed.
- Source file `X.cs` maps to test files `XTests.cs` when present.
- Test file `XTests.cs` maps to filter `FullyQualifiedName~XTests`.
- No matching test file for a source file forces full layer fallback for that source layer.
- OR-combine multiple filters with `|`.
- For a pure core change: emit core filter, skip api/desktop.
- For a pure backend change: emit full core + backend filter, skip desktop.
- For desktop change: emit full core/api + desktop filter.

### Verification

- Run `sh scripts/tests/test-affected-test-filter.sh` and expect all cases green.
- Run `sh -n .husky/pre-commit` for syntax.
- Run a non-committing smoke check with a staged core file and inspect the selected filter.

### Follow-up 2026-12-13: staged-only scoping

- [x] Run C# checks against an export of the index (`staged-snapshot.sh`), not the working tree.
- [x] Run only the changed layer's tests (no core tests for backend-only changes, no api/core tests for desktop-only changes).
- [x] Map related tests by exact name, interface convention, mirrored folder, then type-name prefix.
- [x] Regression tests: `scripts/tests/test-affected-test-filter.sh`, `test-api-test-filter.sh`, `test-staged-snapshot.sh`.
- [x] Green end-to-end smoke with an isolated index in the snapshot.

Note: committing is currently blocked because HEAD's `tests/Eling.Core.Tests/RedisKeyMutationServiceTests.cs` references a `DatabaseConnection.ReadOnly` member that only exists in another session's uncommitted working-tree fix. The hook correctly refuses to land a non-compiling tree; wait for that fix to be committed.
