#!/usr/bin/env bash
# XD01-534: the k6 load suite against the isolated test stack — gateway rate limiting and PostGIS spatial load budgets.
# Boots, runs and tears down the stack through scripts/test-e2e.sh (`--suite perf`, tests/e2e/suites/perf.sh), so the
# stack's lifecycle, artifacts (TestResults/e2e/) and teardown stay in one place.
#
#   scripts/test-perf.sh [rate-limits|spatial|all] [test-e2e.sh options: --no-build --keep --observability …]
#
# Scenarios (default all):
#   rate-limits  tests/perf/rate-limits.js — 429 + Retry-After + problem body, organization / subject / client-address
#                buckets, forged and expired tokens, tiles vs api buckets (docs/perf/gateway-rate-limits.md)
#   spatial      tests/perf/spatial-load.js — features/bounds, vector tiles and WFS GetFeature over a seeded grid, kernel
#                and silo, p95/p99 and error-rate budgets (docs/perf/spatial-load-budgets.md)
#   all          both
# k6 runs from the pinned grafana/k6 image inside the stack's network; nothing is installed on the host.
#
# Results: TestResults/perf/<phase>-summary.json (k6 --summary-export), <phase>.txt, gateway and seed logs; the stack's
# own artifacts in TestResults/e2e/. Tuning through the environment (all optional): PERF_RATE_LIMIT_{API,TILE}_TOKENS,
# PERF_RATE_LIMIT_PERIOD_SECONDS, PERF_DURATION, PERF_WARMUP, PERF_RATE_{BOUNDS,TILES,WFS}, PERF_TARGETS,
# PERF_BUDGET_{BOUNDS,TILES,WFS}_{P95,P99}_MS, PERF_MAX_ERROR_RATE, PERF_GRID_{COLUMNS,ROWS}, PERF_K6_IMAGE, PERF_K6_IP.
#
# Exit codes: 0 every threshold held; 1 a threshold or check failed (or the suite could not run); 2 usage; 3–6 as
# scripts/test-e2e.sh (prerequisite, build, stack unhealthy, suite missing).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

scenarios=all
case "${1:-}" in
  rate-limits|spatial|all) scenarios="$1"; shift ;;
  -h|--help) sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; exit 0 ;;
  ""|--*) ;;
  *) echo "test-perf: unknown scenario '$1' (rate-limits, spatial or all)" >&2; exit 2 ;;
esac

rm -rf "$repo_root/TestResults/perf"
mkdir -p "$repo_root/TestResults/perf"

export E2E_PERF_SCENARIOS="$scenarios"
# Postgres keeps its data on tmpfs, inside its memory limit: the seeded grid plus a load run's connections need more than
# the stack's default 1 GiB (deploy/docker-compose.test.yaml).
export E2E_POSTGRES_MEM_LIMIT="${E2E_POSTGRES_MEM_LIMIT:-3g}"
exec "$repo_root/scripts/test-e2e.sh" --suite perf "$@"
