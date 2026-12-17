#!/bin/sh
# Read staged repository-relative paths on stdin.
# Print conservative test selections for Core/API/Desktop C# layers.
# Usage: affected-test-filter.sh [repo-root]
set -u

ROOT=${1:-.}
CORE_LIST=
API_LIST=
DESKTOP_LIST=
CORE_TOUCHED=0
API_TOUCHED=0
DESKTOP_TOUCHED=0
CORE_FULL=0
API_FULL=0
DESKTOP_FULL=0
CORE_CONV=0
API_CONV=0
DESKTOP_CONV=0
GLOBAL_FULL=0

append_unique() {
    list_name=$1
    value=$2
    eval "current=\$$list_name"
    case "|$current|" in
        *"|$value|"*) return 0 ;;
    esac
    eval "$list_name=\"\${current}|$value\""
}

has_test_class() {
    test_file=$1
    test_name=$2
    [ -f "$test_file" ] || return 1
    grep -Eq "(^|[^A-Za-z0-9_])class[[:space:]]+$test_name([^A-Za-z0-9_]|$)" "$test_file" || return 1
    grep -Eq '\[(Fact|Theory)([^A-Za-z0-9_]|$)' "$test_file" || return 1
}

is_csharp_identifier() {
    case "$1" in
        ''|*[!A-Za-z0-9_]*|[0-9]*) return 1 ;;
        *) return 0 ;;
    esac
}

has_matching_test() {
    test_dir=$1
    test_name=$2
    [ -d "$ROOT/$test_dir" ] || return 1
    is_csharp_identifier "$test_name" || return 1
    test_file=$(find "$ROOT/$test_dir" -type f -name "$test_name.cs" 2>/dev/null | head -n 1)
    [ -n "$test_file" ] || return 1
    has_test_class "$test_file" "$test_name"
}

# Class names declared in *Tests.cs files under a directory.
test_class_names() {
    dir=$1
    [ -d "$ROOT/$dir" ] || return 0
    find "$ROOT/$dir" -type f -name '*Tests.cs' 2>/dev/null | while IFS= read -r f; do
        sed -n 's/.*class[[:space:]][[:space:]]*\([A-Za-z_][A-Za-z0-9_]*\).*/\1/p' "$f"
    done | sort -u
}

related_names() {
    dir=$1
    for n in $(test_class_names "$dir"); do
        case "$n" in
            *Tests) ;;
            *) continue ;;
        esac
        is_csharp_identifier "$n" || continue
        printf '%s\n' "$n"
    done
}

# Class names in test files whose name starts with PREFIX.
prefix_test_names() {
    test_dir=$1
    prefix=$2
    [ -d "$ROOT/$test_dir" ] || return 0
    find "$ROOT/$test_dir" -type f -name "${prefix}*Tests.cs" 2>/dev/null | while IFS= read -r f; do
        sed -n 's/.*class[[:space:]][[:space:]]*\([A-Za-z_][A-Za-z0-9_]*\).*/\1/p' "$f"
    done | sort -u
}

# Every CamelCase token of the type name (length >= 3) that has tests:
# RenameSkillRequest -> Skill*Tests.
token_test_names() {
    test_dir=$1
    base=$2
    for token in $(printf '%s' "$base" | sed 's/[A-Z]/ &/g' | tr ' ' '\n'); do
        [ ${#token} -ge 3 ] || continue
        prefix_test_names "$test_dir" "$token"
    done | sort -u
}

# Append filters for the tests related to one changed source file:
# exact XTests, the interface's implementation test (ISkillService ->
# SkillServiceTests), then the nearest mirrored test folder (walking up from
# the source's own folder). Returns 1 when nothing was found, so the caller
# can fall back to the full layer.
map_source_tests() {
    list_name=$1
    test_dir=$2
    subpath=$3
    base=$4
    found=0

    if has_matching_test "$test_dir" "${base}Tests"; then
        append_unique "$list_name" "FullyQualifiedName~${base}Tests"
        found=1
    fi

    case "$base" in
        I[A-Z]*)
            alt=${base#I}
            if has_matching_test "$test_dir" "${alt}Tests"; then
                append_unique "$list_name" "FullyQualifiedName~${alt}Tests"
                found=1
            fi
            ;;
    esac

    folder=$(dirname "$subpath")
    while [ -n "$folder" ] && [ "$folder" != "." ] && [ "$folder" != "/" ]; do
        names=$(related_names "$test_dir/$folder")
        if [ -n "$names" ]; then
            for n in $names; do
                append_unique "$list_name" "FullyQualifiedName~$n"
            done
            found=1
            break
        fi
        folder=$(dirname "$folder")
    done

    # Last heuristic: any CamelCase token of the type name that has tests,
    # e.g. RenameSkillRequest -> Skill*Tests, SkillFileFormat -> Skill*Tests.
    if [ "$found" = "0" ]; then
        names=$(token_test_names "$test_dir" "$base")
        if [ -n "$names" ]; then
            for n in $names; do
                case "$n" in
                    *Tests) append_unique "$list_name" "FullyQualifiedName~$n" ;;
                esac
            done
            found=1
        fi
    fi

    [ "$found" = "1" ]
}

emit_list() {
    list_name=$1
    eval "current=\$$list_name"
    if [ -n "$current" ]; then
        printf '%s' "$current" | sed 's/^|//'
    fi
}

is_global_build_file() {
    p=$1
    case "$p" in
        # The hook's own shell code is covered by scripts/tests/*.sh, not by
        # the C# suites; a shell edit must not rebuild three C# layers.
        scripts/hooks/*|scripts/tests/*) return 1 ;;
        # The relay's job setup is backend behavior: it maps to the shell-job
        # tests in the main loop below, not to a full three-layer rebuild.
        scripts/DevRelay.cs) return 1 ;;
        # Exact names are rooted at the repo root: a nested package.json
        # belongs to that package only and must not force every C# layer.
        Directory.Build|Directory.Build.*|Eling.slnx|mise.toml|package.json|pnpm-lock.yaml) return 0 ;;
        .husky/*|scripts/*) return 0 ;;
        *.csproj|*.props|*.targets) return 0 ;;
    esac
    return 1
}

# Keep input order stable; unique OR terms are handled below.
INPUT=$(mktemp 2>/dev/null || printf '')
if [ -n "$INPUT" ]; then
    trap 'rm -f "$INPUT"' EXIT HUP INT TERM
    cat > "$INPUT"
    input_source=$INPUT
else
    INPUT=${TMPDIR:-/tmp}/affected-test-filter.$$
    trap 'rm -f "$INPUT"' EXIT HUP INT TERM
    cat > "$INPUT"
    input_source=$INPUT
fi

while IFS= read -r path || [ -n "$path" ]; do
    path=$(printf '%s' "$path" | tr '\r' '\n' | sed -n '1p' | tr '\\' '/')
    [ -n "$path" ] || continue

    if is_global_build_file "$path"; then
        GLOBAL_FULL=1
        case "$path" in
            Directory.Build.*|Directory.Build|Eling.slnx|mise.toml|package.json|pnpm-lock.yaml|.husky/*|scripts/*)
                GLOBAL_FULL=1
                ;;
        esac
    fi

    case "$path" in
        src/backend/Eling.Core/*)
            CORE_TOUCHED=1
            case "$path" in
                *.cs)
                    subpath=${path#src/backend/Eling.Core/}
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        AssemblyInfo|GlobalUsings) CORE_FULL=1 ;;
                        *)
                            if map_source_tests CORE_LIST tests/Eling.Core.Tests "$subpath" "$base"; then :; else CORE_CONV=1; fi
                            ;;
                    esac
                    ;;
                *) CORE_FULL=1 ;;
            esac
            ;;
        src/backend/Eling.Backend/*)
            API_TOUCHED=1
            case "$path" in
                *.cs)
                    subpath=${path#src/backend/Eling.Backend/}
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        AssemblyInfo|GlobalUsings) API_FULL=1 ;;
                        *)
                            if map_source_tests API_LIST tests/Eling.Backend.Tests "$subpath" "$base"; then :; else API_CONV=1; fi
                            ;;
                    esac
                    ;;
                *) API_FULL=1 ;;
            esac
            ;;
        src/backend/*)
            API_TOUCHED=1
            API_FULL=1
            ;;
        src/desktop/*)
            DESKTOP_TOUCHED=1
            case "$path" in
                *.cs)
                    subpath=${path#src/desktop/Eling.Desktop/}
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        AssemblyInfo|GlobalUsings) DESKTOP_FULL=1 ;;
                        *)
                            if map_source_tests DESKTOP_LIST tests/Eling.Desktop.Tests "$subpath" "$base"; then :; else DESKTOP_FULL=1; fi
                            ;;
                    esac
                    ;;
                *) DESKTOP_FULL=1 ;;
            esac
            ;;
        tests/Eling.Core.Tests/*)
            CORE_TOUCHED=1
            case "$path" in
                *.cs)
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        *Tests)
                            if is_csharp_identifier "$base" && has_test_class "$ROOT/$path" "$base"; then
                                append_unique CORE_LIST "FullyQualifiedName~$base"
                            else
                                CORE_CONV=1
                            fi
                            ;;
                        *) CORE_CONV=1 ;;
                    esac
                    ;;
                *) CORE_CONV=1 ;;
            esac
            ;;
        tests/Eling.Backend.Tests/*)
            API_TOUCHED=1
            case "$path" in
                *.cs)
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        *Tests)
                            if is_csharp_identifier "$base" && has_test_class "$ROOT/$path" "$base"; then
                                append_unique API_LIST "FullyQualifiedName~$base"
                            else
                                API_CONV=1
                            fi
                            ;;
                        *) API_CONV=1 ;;
                    esac
                    ;;
                *) API_CONV=1 ;;
            esac
            ;;
        tests/Eling.Desktop.Tests/*)
            DESKTOP_TOUCHED=1
            case "$path" in
                *.cs)
                    base=${path##*/}; base=${base%.cs}
                    case "$base" in
                        *Tests)
                            if is_csharp_identifier "$base" && has_test_class "$ROOT/$path" "$base"; then
                                append_unique DESKTOP_LIST "FullyQualifiedName~$base"
                            else
                                DESKTOP_FULL=1
                            fi
                            ;;
                        *) DESKTOP_FULL=1 ;;
                    esac
                    ;;
                *) DESKTOP_FULL=1 ;;
            esac
            ;;
        tests/*)
            CORE_TOUCHED=1
            API_TOUCHED=1
            DESKTOP_TOUCHED=1
            CORE_FULL=1
            API_FULL=1
            DESKTOP_FULL=1
            ;;
        scripts/DevRelay.cs)
            # The relay hosts the backend and assigns it to its job object, so
            # its changes are backend behavior; the shell-job tests are the
            # ones that cover that seam.
            API_TOUCHED=1
            append_unique API_LIST "FullyQualifiedName~ShellJobLauncherTests"
            append_unique API_LIST "FullyQualifiedName~ShellJobToolTests"
            ;;
    esac

    if is_global_build_file "$path"; then
        case "$path" in
            Directory.Build.*|Directory.Build|Eling.slnx|mise.toml|package.json|pnpm-lock.yaml)
                CORE_TOUCHED=1; API_TOUCHED=1; DESKTOP_TOUCHED=1
                CORE_FULL=1; API_FULL=1; DESKTOP_FULL=1
                ;;
            *.csproj|*.props|*.targets)
                case "$path" in
                    src/backend/Eling.Core/*|tests/Eling.Core.Tests/*) CORE_TOUCHED=1; CORE_FULL=1 ;;
                    src/backend/Eling.Backend/*|tests/Eling.Backend.Tests/*) API_TOUCHED=1; CORE_TOUCHED=1; API_FULL=1; CORE_FULL=1 ;;
                    src/desktop/*|tests/Eling.Desktop.Tests/*) DESKTOP_TOUCHED=1; CORE_TOUCHED=1; API_TOUCHED=1; DESKTOP_FULL=1; CORE_FULL=1; API_FULL=1 ;;
                    *) CORE_TOUCHED=1; API_TOUCHED=1; DESKTOP_TOUCHED=1; CORE_FULL=1; API_FULL=1; DESKTOP_FULL=1 ;;
                esac
                ;;
            .husky/*|scripts/*)
                CORE_TOUCHED=1; API_TOUCHED=1; DESKTOP_TOUCHED=1
                CORE_FULL=1; API_FULL=1; DESKTOP_FULL=1
                ;;
        esac
    fi
done < "$input_source"

if [ "$GLOBAL_FULL" = "1" ]; then
    CORE_FULL=1; API_FULL=1; DESKTOP_FULL=1
fi

print_layer() {
    name=$1
    touched_name=$2
    full_name=$3
    list_name=$4
    conv_name=$5
    eval "touched=\$$touched_name"
    eval "full=\$$full_name"
    eval "conv=\$$conv_name"
    if [ "$touched" != "1" ]; then
        printf 'SKIP %s\n' "$name"
    elif [ "$full" = "1" ]; then
        printf 'FILTER %s FULL\n' "$name"
    else
        filter=$(emit_list "$list_name")
        if [ -n "$filter" ]; then
            printf 'FILTER %s %s\n' "$name" "$filter"
        elif [ "$conv" = "1" ]; then
            # No related test file was found; the source still compiles, and
            # whole-tree convention tests still run. Never the full suite here.
            printf 'FILTER %s FullyQualifiedName~ConventionTests\n' "$name"
        else
            printf 'FILTER %s FULL\n' "$name"
        fi
    fi
}

print_layer core CORE_TOUCHED CORE_FULL CORE_LIST CORE_CONV
print_layer api API_TOUCHED API_FULL API_LIST API_CONV
print_layer desktop DESKTOP_TOUCHED DESKTOP_FULL DESKTOP_LIST DESKTOP_CONV
