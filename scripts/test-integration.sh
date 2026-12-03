#!/usr/bin/env bash
# ==============================================================================
# Level A integration suites (Testcontainers) — docs/testing/integration-testing-strategy.md §5
# ==============================================================================
# Usage: scripts/test-integration.sh [postgres|messaging|gateway|providers|serviceorder|observability|contracts|all] [dotnet test args...]
#
#   all (default) — every test tagged [Trait("Category", "Integration")]
#   <suite>       — only Category=Integration&SubCategory=<Suite>
#   contracts     — the Protobuf and HTTP contract checks, Category=Contract (XD01-528); no Docker needed
#
# Any further arguments go to `dotnet test` as they are, e.g. `--no-build -c Release`.
# TRX results are written to TestResults/integration/. Needs a running Docker daemon.
# Exit code: dotnet test's; 2 for an unknown suite; 3 when Docker is unreachable.
# ==============================================================================

set -euo pipefail

usage() {
    printf 'Usage: %s [postgres|messaging|gateway|providers|serviceorder|observability|contracts|all] [dotnet test args...]\n' "$(basename "$0")" >&2
}

SUITE="all"
if [[ $# -gt 0 && "$1" != -* ]]; then
    SUITE="$1"
    shift
fi

case "${SUITE}" in
    all) FILTER="Category=Integration" ;;
    postgres) FILTER="Category=Integration&SubCategory=Postgres" ;;
    messaging) FILTER="Category=Integration&SubCategory=Messaging" ;;
    gateway) FILTER="Category=Integration&SubCategory=Gateway" ;;
    providers) FILTER="Category=Integration&SubCategory=Providers" ;;
    serviceorder) FILTER="Category=Integration&SubCategory=ServiceOrder" ;;
    observability) FILTER="Category=Integration&SubCategory=Observability" ;;
    contracts) FILTER="Category=Contract" ;;
    -h|--help) usage; exit 0 ;;
    *)
        printf 'Unknown suite: %s\n' "${SUITE}" >&2
        usage
        exit 2
        ;;
esac

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "${ROOT_DIR}"

if [[ "${SUITE}" != "contracts" ]] && ! docker info >/dev/null 2>&1; then
    printf 'Docker is not reachable (docker info failed): the integration suites start Testcontainers. Start Docker (or set DOCKER_HOST) and retry.\n' >&2
    exit 3
fi

export GEOASSETS_TESTCONTAINERS_REUSE="${GEOASSETS_TESTCONTAINERS_REUSE:-true}"

RESULTS_DIR="${ROOT_DIR}/TestResults/integration"
mkdir -p "${RESULTS_DIR}"

printf 'Integration suite: %s (filter: %s)\n' "${SUITE}" "${FILTER}"

set +e
dotnet test GeoAssets.sln \
    --filter "${FILTER}" \
    --logger "trx" \
    --results-directory "${RESULTS_DIR}" \
    "$@"
STATUS=$?
set -e

exit "${STATUS}"
