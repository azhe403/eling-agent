#!/bin/sh
# Regression test for scripts/hooks/api-test-filter.sh.
set -eu

ROOT=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
HELPER="$ROOT/scripts/hooks/api-test-filter.sh"
FAIL=0

expect() {
    name=$1
    input=$2
    expected=$3
    actual=$(sh "$HELPER" "$input")
    if [ "$actual" != "$expected" ]; then
        printf 'FAIL %s\n--- expected ---\n%s\n--- actual ---\n%s\n' "$name" "$expected" "$actual" >&2
        FAIL=1
    else
        printf 'ok %s\n' "$name"
    fi
}

expect "full api filter" "FULL" 'FullyQualifiedName!~DashboardLifecycleTests'
expect "empty api filter" "" 'FullyQualifiedName!~DashboardLifecycleTests'

expect "single api target excludes dashboard lifecycle" \
    'FullyQualifiedName~ApikerApprovalTests' \
    '(FullyQualifiedName~ApikerApprovalTests|FullyQualifiedName~ConventionTests|FullyQualifiedName~ToolCatalogTests|FullyQualifiedName~ElasticsearchWriteVerbSweepTests)&FullyQualifiedName!~DashboardLifecycleTests'

expect "or-combined api targets are grouped before exclusion" \
    'FullyQualifiedName~ApikerApprovalTests|FullyQualifiedName~DashboardLifecycleTests' \
    '(FullyQualifiedName~ApikerApprovalTests|FullyQualifiedName~DashboardLifecycleTests|FullyQualifiedName~ConventionTests|FullyQualifiedName~ToolCatalogTests|FullyQualifiedName~ElasticsearchWriteVerbSweepTests)&FullyQualifiedName!~DashboardLifecycleTests'

if [ "$FAIL" -ne 0 ]; then
    exit 1
fi
