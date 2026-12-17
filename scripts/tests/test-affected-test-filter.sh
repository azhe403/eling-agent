#!/bin/sh
# POSIX shell regression test for scripts/hooks/affected-test-filter.sh.
set -eu

ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
HELPER="$ROOT/scripts/hooks/affected-test-filter.sh"
FAIL=0

run_helper() {
    printf '%s' "$1" | sh "$HELPER" "$ROOT" 2>&1 || true
}

fail() {
    printf 'FAIL %s\n--- actual ---\n%s\n' "$1" "$2" >&2
    FAIL=1
}

run_case() {
    name=$1
    input=$2
    expected=$3
    actual=$(run_helper "$input")
    if [ "$actual" != "$expected" ]; then
        fail "$name" "$actual"
    else
        printf 'ok %s\n' "$name"
    fi
}

# Every expected fragment must appear.
run_case_contains() {
    name=$1
    input=$2
    shift 2
    actual=$(run_helper "$input")
    ok=1
    for expected in "$@"; do
        case "$actual" in
            *"$expected"*) ;;
            *) ok=0 ;;
        esac
    done
    if [ "$ok" != "1" ]; then
        fail "$name" "$actual"
    else
        printf 'ok %s\n' "$name"
    fi
}

# Scoped: the term must appear and no full-suite fallback may occur.
run_case_scoped() {
    name=$1
    input=$2
    term=$3
    actual=$(run_helper "$input")
    case "$actual" in
        *FULL*) fail "$name (unexpected FULL)" "$actual" ;;
        *"$term"*) printf 'ok %s\n' "$name" ;;
        *) fail "$name (missing $term)" "$actual" ;;
    esac
}

run_case "no input skips C# layers" "" "SKIP core
SKIP api
SKIP desktop"

run_case "docs-only skips C# layers" "README.md
docs/x.md" "SKIP core
SKIP api
SKIP desktop"

run_case_scoped "core source maps to core tests" "src/backend/Eling.Core/Apiker/ApikerHttpExecutor.cs" "FullyQualifiedName~ApikerHttpExecutorTests"

run_case "staged core test maps to itself" "tests/Eling.Core.Tests/Apiker/ApikerHttpExecutorTests.cs" "FILTER core FullyQualifiedName~ApikerHttpExecutorTests
SKIP api
SKIP desktop"

run_case_scoped "interface maps to implementation test" "src/backend/Eling.Core/Skill/ISkillService.cs" "FullyQualifiedName~SkillServiceTests"

run_case_scoped "unmirrored folder falls back to type prefix" "src/backend/Eling.Core/Skill/Serialization/SkillFileFormat.cs" "FullyQualifiedName~SkillServiceTests"

run_case "source without any related test runs conventions only" "src/backend/Eling.Core/Nope/NopeThing.cs" "FILTER core FullyQualifiedName~ConventionTests
SKIP api
SKIP desktop"

run_case "staged test without matching class runs conventions only" "tests/Eling.Core.Tests/NopeTests.cs" "FILTER core FullyQualifiedName~ConventionTests
SKIP api
SKIP desktop"

run_case "global build file falls back full" "src/backend/Eling.Core/Apiker/ApikerHttpExecutor.cs
Eling.slnx" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case "hook file forces full layers" ".husky/pre-commit" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case "hook script maps to no C# layer" "scripts/hooks/affected-test-filter.sh" "SKIP core
SKIP api
SKIP desktop"

run_case "hook test script maps to no C# layer" "scripts/tests/test-affected-test-filter.sh" "SKIP core
SKIP api
SKIP desktop"

run_case "other script file forces full layers" "scripts/ci-check.sh" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case_contains "relay maps to shell job tests" "scripts/DevRelay.cs" "SKIP core" "FullyQualifiedName~ShellJobLauncherTests" "FullyQualifiedName~ShellJobToolTests" "SKIP desktop"

run_case "package props forces full layers" "Directory.Packages.props" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case "shared targets forces full layers" "src/Shared.targets" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case "root package manifest forces full layers" "package.json" "FILTER core FULL
FILTER api FULL
FILTER desktop FULL"

run_case "nested package manifest stays out of C# layers" "src/frontend/Eling.Dashboard/package.json" "SKIP core
SKIP api
SKIP desktop"

run_case "core project file maps only core" "src/backend/Eling.Core/Eling.Core.csproj" "FILTER core FULL
SKIP api
SKIP desktop"

run_case_contains "multiple staged changes union filters" "src/backend/Eling.Core/Apiker/ApikerHttpExecutor.cs
src/backend/Eling.Core/Apiker/ApikerCurlParser.cs" "FullyQualifiedName~ApikerHttpExecutorTests" "FullyQualifiedName~ApikerCurlParserTests"

run_case_contains "backend maps api only" "src/backend/Eling.Backend/Apiker/ApikerApproval.cs" "SKIP core" "FullyQualifiedName~ApikerApprovalTests"

run_case_contains "dto maps via a CamelCase token" "src/backend/Eling.Backend/Dtos/RenameSkillRequest.cs" "FILTER api FullyQualifiedName~Skill"

run_case_contains "desktop maps desktop only" "src/desktop/Eling.Desktop/ViewModels/ChatMessageRow.cs" "SKIP core" "SKIP api" "FullyQualifiedName~ChatMessageRowTests"

if [ "$FAIL" -ne 0 ]; then
    exit 1
fi
