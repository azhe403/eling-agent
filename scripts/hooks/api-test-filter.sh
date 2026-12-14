#!/bin/sh
# Build a VSTest filter for backend API tests.
# Usage: api-test-filter.sh [FILTER|FULL]
set -u

API_FILTER=${1:-}

if [ -n "$API_FILTER" ] && [ "$API_FILTER" != "FULL" ]; then
    printf '(%s|FullyQualifiedName~ConventionTests|FullyQualifiedName~ToolCatalogTests|FullyQualifiedName~ElasticsearchWriteVerbSweepTests)&FullyQualifiedName!~DashboardLifecycleTests' "$API_FILTER"
else
    printf 'FullyQualifiedName!~DashboardLifecycleTests'
fi
