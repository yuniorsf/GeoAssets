#!/usr/bin/env bash
# XD01-534: the k6 load suite — gateway rate limiting (tests/perf/rate-limits.js) and PostGIS spatial load budgets
# (tests/perf/spatial-load.js) against the running test stack. Normally started by scripts/test-perf.sh, which boots the
# stack through `scripts/test-e2e.sh --suite perf`; runnable on its own against a stack started with
# `scripts/test-e2e.sh --keep` once the E2E_* variables are exported.
#
# Opt-in: it runs only when E2E_PERF_SCENARIOS is set (rate-limits | spatial | all; scripts/test-perf.sh sets it), so
# `scripts/test-e2e.sh --suite all` stays the functional suites unless asked for the load suite as well.
#
# k6 runs from the pinned grafana/k6 image (PERF_K6_IMAGE), inside the stack's network at a fixed address (PERF_K6_IP,
# default .250 of the stack's subnet): it reaches gateway:8080 and idp:8443 directly — no Docker Desktop port proxy in
# the measured path, the same addresses on Linux and macOS — and the gateway can trust exactly that address's
# X-Forwarded-For. Each phase recreates the gateway (`up --no-deps gateway`) with the settings it needs and the trap
# recreates it again with the stack's own on exit, so the stack is left as it was found.
#
#   rate-limits  gateway: api bucket PERF_RATE_LIMIT_API_TOKENS (12), tiles bucket PERF_RATE_LIMIT_TILE_TOKENS (8), one
#                token back every PERF_RATE_LIMIT_PERIOD_SECONDS (300) — nothing refills during the run —, the k6
#                address as trusted proxy, 1 s token clock skew. Fresh buckets: the gateway is new.
#   spatial      seeds deploy/test/db/seed/perf-grid.sql into the kernel and the COELBA silo (idempotent), gateway
#                buckets far above the offered load (the limiter is not what is measured), then the load profile.
#
# Results in ${PERF_RESULTS_DIR:-TestResults/perf}/: <phase>-summary.json (k6 --summary-export), <phase>.txt (k6's
# output), gateway-<phase>.log, ps-<phase>.txt. Exit code: 0 when every phase's thresholds held; 1 otherwise (k6 exits 99 on a failed
# threshold); 2 on a usage error; 3 when the stack or Docker is not reachable.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
cd "$repo_root"

scenarios="${E2E_PERF_SCENARIOS:-}"
if [[ -z "$scenarios" ]]; then
  echo "perf: skipped — the k6 load suite runs through scripts/test-perf.sh [rate-limits|spatial|all]" \
    "(or set E2E_PERF_SCENARIOS)."
  exit 0
fi
case "$scenarios" in
  rate-limits) phases=(rate-limits) ;;
  spatial) phases=(spatial) ;;
  all) phases=(rate-limits spatial) ;;
  *) echo "perf: E2E_PERF_SCENARIOS must be rate-limits, spatial or all (got '$scenarios')" >&2; exit 2 ;;
esac

: "${E2E_IDP_CA_CERT:?set the E2E_* variables (scripts/test-e2e.sh --suite perf exports them)}"
project="${E2E_COMPOSE_PROJECT:-geoassets-test}"
compose_file="${E2E_COMPOSE_FILE:-$repo_root/deploy/docker-compose.test.yaml}"
compose=(docker compose -p "$project" -f "$compose_file")
network="${project}_default"

# grafana/k6 v2.4.0 (2026-11-12), the multi-arch index digest.
k6_image="${PERF_K6_IMAGE:-grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276}"
results="${PERF_RESULTS_DIR:-$repo_root/TestResults/perf}"
mkdir -p "$results"

api_tokens="${PERF_RATE_LIMIT_API_TOKENS:-12}"
tile_tokens="${PERF_RATE_LIMIT_TILE_TOKENS:-8}"
period_seconds="${PERF_RATE_LIMIT_PERIOD_SECONDS:-300}"
grid_columns="${PERF_GRID_COLUMNS:-200}"
grid_rows="${PERF_GRID_ROWS:-100}"

docker network inspect "$network" >/dev/null 2>&1 || { echo "perf: network $network not found — is the stack up?" >&2; exit 3; }
if [[ -z "${PERF_K6_IP:-}" ]]; then
  subnet="$(docker network inspect "$network" -f '{{(index .IPAM.Config 0).Subnet}}')"
  base="${subnet%/*}"
  PERF_K6_IP="${base%.*}.250"
fi
k6_container="${project}-k6-$$"

restore_gateway() {
  # The stack's own gateway settings again (whatever the caller's environment gave the stack at boot).
  echo "perf: restoring the gateway's settings…" >&2
  "${compose[@]}" up -d --no-deps --wait --wait-timeout 120 gateway >/dev/null 2>&1 \
    || echo "perf: warning — could not restore the gateway (docker compose -p $project up -d gateway)" >&2
}

cleanup() {
  docker rm -f "$k6_container" >/dev/null 2>&1 || true
  restore_gateway
}
trap cleanup EXIT
trap 'exit 130' INT TERM

# recreate_gateway <phase> <VAR=value…>: the gateway with these compose overrides (deploy/docker-compose.test.yaml).
recreate_gateway() {
  local phase="$1"
  shift
  echo "perf: recreating the gateway for '$phase' ($*)" >&2
  if ! env "$@" "${compose[@]}" up -d --no-deps --wait --wait-timeout 120 gateway > "$results/gateway-up-${phase}.log" 2>&1; then
    echo "perf: the gateway did not come back healthy ($results/gateway-up-${phase}.log)" >&2
    return 1
  fi
}

# run_k6 <phase> <script> [-e NAME=value…]
run_k6() {
  local phase="$1" script="$2"
  shift 2
  local started rc
  started="$(date +%s)"
  set +e
  docker run --rm --name "$k6_container" \
    --network "$network" --ip "$PERF_K6_IP" \
    --user "$(id -u):$(id -g)" \
    -v "$repo_root/tests/perf:/perf:ro" \
    -v "$results:/results" \
    -v "$E2E_IDP_CA_CERT:/ca/idp-ca.crt:ro" \
    -e SSL_CERT_FILE=/ca/idp-ca.crt \
    -e K6_NO_COLOR=true \
    "$@" \
    "$k6_image" run --no-usage-report --quiet \
    --summary-export "/results/${phase}-summary.json" \
    "/perf/${script}" 2>&1 | tee "$results/${phase}.txt"
  rc=${PIPESTATUS[0]}
  set -e
  echo "perf: $phase finished in $(( $(date +%s) - started ))s with k6 exit code $rc" >&2
  "${compose[@]}" logs --no-color --since "$(( $(date +%s) - started + 5 ))s" gateway > "$results/gateway-${phase}.log" 2>&1 || true
  # The services' state after the run (an OOM-killed Postgres shows as Exited (137)).
  "${compose[@]}" ps -a > "$results/ps-${phase}.txt" 2>&1 || true
  return "$rc"
}

phase_rate_limits() {
  recreate_gateway rate-limits \
    "E2E_GATEWAY_RATE_LIMIT_API_TOKENS=$api_tokens" "E2E_GATEWAY_RATE_LIMIT_API_REFILL=1" \
    "E2E_GATEWAY_RATE_LIMIT_API_PERIOD_SECONDS=$period_seconds" \
    "E2E_GATEWAY_RATE_LIMIT_TILE_TOKENS=$tile_tokens" "E2E_GATEWAY_RATE_LIMIT_TILE_REFILL=1" \
    "E2E_GATEWAY_RATE_LIMIT_TILE_PERIOD_SECONDS=$period_seconds" \
    "E2E_GATEWAY_TRUSTED_PROXY=$PERF_K6_IP" "E2E_GATEWAY_TOKEN_CLOCK_SKEW_SECONDS=1" || return 1
  run_k6 rate-limits rate-limits.js \
    -e "PERF_RATE_LIMIT_API_TOKENS=$api_tokens" \
    -e "PERF_RATE_LIMIT_TILE_TOKENS=$tile_tokens" \
    -e "PERF_RATE_LIMIT_PERIOD_SECONDS=$period_seconds" \
    -e PERF_GATEWAY_CLOCK_SKEW_SECONDS=1
}

seed_grid() {
  local entry db owner started
  # The kernel's callers have no organization data scope: its grid is shared. The silo's is COELBA's.
  for entry in geoassets:00000000-0000-0000-0000-000000000000 geoassets_coelba:c1000000-0000-4000-8000-000000000526; do
    db="${entry%%:*}"
    owner="${entry#*:}"
    started="$(date +%s)"
    if ! "${compose[@]}" exec -T postgres psql -X -q -v ON_ERROR_STOP=1 -U postgres -d "$db" \
      -v "perf_columns=$grid_columns" -v "perf_rows=$grid_rows" -v "perf_organization=$owner" \
      < deploy/test/db/seed/perf-grid.sql > "$results/seed-${db}.log" 2>&1; then
      echo "perf: seeding the perf grid into $db failed ($results/seed-${db}.log)" >&2
      return 1
    fi
    echo "perf: perf grid in $db ($(( $(date +%s) - started ))s): $("${compose[@]}" exec -T postgres psql -X -tA -U postgres \
      -d "$db" -c "SELECT count(*) FROM geo_entity WHERE \"Id\" LIKE 'perf-%'" 2>/dev/null) features" >&2
  done
}

phase_spatial() {
  seed_grid || return 1
  recreate_gateway spatial \
    "E2E_GATEWAY_RATE_LIMIT_API_TOKENS=1000000" "E2E_GATEWAY_RATE_LIMIT_API_REFILL=1000000" \
    "E2E_GATEWAY_RATE_LIMIT_TILE_TOKENS=1000000" "E2E_GATEWAY_RATE_LIMIT_TILE_REFILL=1000000" || return 1
  local passthrough=() name
  for name in $(compgen -e | grep -E '^PERF_(RATE|BUDGET|MAX_ERROR_RATE|DURATION|WARMUP|TARGETS|SILO_DOMAIN|USERNAME)' || true); do
    passthrough+=(-e "$name=${!name}")
  done
  run_k6 spatial spatial-load.js \
    -e "PERF_GRID_COLUMNS=$grid_columns" -e "PERF_GRID_ROWS=$grid_rows" ${passthrough[@]+"${passthrough[@]}"}
}

status=0
for phase in "${phases[@]}"; do
  echo "perf: phase '$phase'…" >&2
  case "$phase" in
    rate-limits) phase_rate_limits || status=1 ;;
    spatial) phase_spatial || status=1 ;;
  esac
done

if [[ $status -eq 0 ]]; then
  echo "perf: every threshold held (${phases[*]}); results in ${results#"$repo_root"/}" >&2
else
  echo "perf: FAILED — see ${results#"$repo_root"/}/<phase>.txt and <phase>-summary.json" >&2
fi
exit "$status"
