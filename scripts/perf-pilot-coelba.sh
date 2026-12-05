#!/usr/bin/env bash
# XD01-558: runs tests/perf/pilot-coelba.js against the RUNNING local stack's gateway (Compose project "geoassets", network
# geoassets_default), from the pinned grafana/k6 image — nothing is installed on the host.
#
#   scripts/perf-pilot-coelba.sh <service|member> <token file> <pole ids file> [results dir]
#
# The token file holds one bearer token (0600, never echoed): a GeoAssets.ServiceCaller client-credentials token for
# "service", a COELBA member's token for "member" (see the record, docs/perf/XD01-558-pilot-rehearsal-perf.md). The pole
# ids file is a JSON array of COELBA pole ids around Salvador (the record has the query). PERF_* variables pass through.
set -euo pipefail

caller="${1:?service or member}"
token_file="${2:?token file}"
ids_file="${3:?pole ids file}"
repo_root="$(cd "$(dirname "$0")/.." && pwd)"
results="${4:-$repo_root/TestResults/perf}"
mkdir -p "$results"

# grafana/k6 v2.4.0 (2026-11-12), the multi-arch index digest — the same pin as tests/e2e/suites/perf.sh.
k6_image="${PERF_K6_IMAGE:-grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276}"
network="${PERF_NETWORK:-geoassets_default}"

env_args=()
while IFS='=' read -r name _; do
  env_args+=(-e "$name")
done < <(env | grep -E '^PERF_(DURATION|WARMUP|RATE_[A-Z]+|BUDGET_[A-Z0-9_]+|MAX_ERROR_RATE|GATEWAY_URL|SILO_DOMAIN|SILO_ORGANIZATION_ID|MEMBER_EXTRA)=' || true)

docker run --rm --network "$network" \
  -v "$repo_root/tests/perf:/scripts:ro" \
  -v "$(cd "$(dirname "$token_file")" && pwd)/$(basename "$token_file"):/secrets/token:ro" \
  -v "$(cd "$(dirname "$ids_file")" && pwd)/$(basename "$ids_file"):/data/pole-ids.json:ro" \
  -v "$results:/results" \
  -e PERF_CALLER="$caller" "${env_args[@]}" \
  "$k6_image" run --quiet --summary-export "/results/pilot-coelba-$caller-summary.json" /scripts/pilot-coelba.js \
  2>&1 | tee "$results/pilot-coelba-$caller.txt"
