#!/usr/bin/env bash
# XD01-531: boots the isolated end-to-end stack (deploy/docker-compose.test.yaml, Compose project geoassets-test), runs a
# suite against it, collects artifacts on failure and tears it down (down -v --remove-orphans) — unless --keep.
#
#   scripts/test-e2e.sh [--suite <name>] [--no-build] [--keep] [--observability] [--wait-timeout <s>]
#                       [--map-render-mode MapLibre|Leaflet|Canvas]
#   scripts/test-e2e.sh --prune-images
#
# Suites (--suite, default smoke):
#   smoke       deploy/test/smoke/smoke.sh — tokens per persona, gateway, kernel, silos, web, broker (bash + curl + jq)
#   playwright  tests/e2e/suites/playwright.sh when present, else `npm ci && npx playwright test` in tests/e2e when
#               tests/e2e/package.json exists (XD01-532)
#   orders      tests/e2e/suites/orders.sh (XD01-533)
#   <name>      tests/e2e/suites/<name>.sh — any other suite a later ticket adds (e.g. k6, XD01-534)
#   all         smoke, then every suite of tests/e2e/suites/*.sh (and playwright when tests/e2e/package.json exists)
# A suite runs from the repo root with the E2E_* variables below in its environment (see deploy/test/README.md).
#
# Images (XD01-591): built as geoassets-test/<name>:$GEOASSETS_TEST_IMAGE_TAG — by default one tag per checkout,
# wt-<directory>-<first 10 hex of the SHA-256 of its physical path>, so two worktrees never overwrite each other's images
# (the Compose project, ports and network stay one: one stack at a time). Set GEOASSETS_TEST_IMAGE_TAG to pin another
# (CI pins the commit). Each image is labelled org.opencontainers.image.revision (HEAD at build time) and
# org.geoassets.test.checkout (this checkout's path); TestResults/e2e/images.txt lists what every container ran.
#
# Options:
#   --no-build        use this checkout's images already built (geoassets-test/*:<tag>); exit 3 if one is missing —
#                     never another checkout's or :local
#   --keep            leave the stack running afterwards (tear it down later with the `down` command printed at the end)
#   --observability   also start grafana/otel-lgtm (Grafana on http://localhost:18300) and export every host's OTLP to it
#   --wait-timeout s  how long `up --wait` may take (default 900)
#   --map-render-mode m
#                     the web client's MapInterop:RenderMode (default MapLibre). In Leaflet or Canvas the Playwright suite
#                     runs the specs of tests/e2e/specs/web-leaflet/ instead of the MapLibre ones (XD01-691); exported to
#                     the suites as E2E_MAP_RENDER_MODE
#   --prune-images    remove the geoassets-test/* tags whose checkout (label org.geoassets.test.checkout) no longer
#                     exists, and the untagged images such a label marks; never :local, an unlabelled image, an existing
#                     checkout's tag or an image a container uses. Runs no stack and no suite.
#
# Exit codes:
#   0  the suite passed
#   1  the suite failed (artifacts in TestResults/e2e/)
#   2  usage error (unknown option or suite)
#   3  a prerequisite is missing: docker / docker compose unreachable, curl or jq not on the PATH, or (--no-build) this
#      checkout's images
#   4  building an image failed
#   5  the stack did not come up healthy (`up --wait` failed or timed out)
#   6  the requested suite is not present yet (e.g. --suite playwright before tests/e2e exists)
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

project=geoassets-test
compose_file=deploy/docker-compose.test.yaml
artifacts="$repo_root/TestResults/e2e"

suite=smoke
build=true
keep=false
observability=false
wait_timeout=900
prune=false
map_render_mode=MapLibre

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --suite) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; suite="$2"; shift 2 ;;
    --suite=*) suite="${1#*=}"; shift ;;
    --no-build) build=false; shift ;;
    --keep) keep=true; shift ;;
    --observability) observability=true; shift ;;
    --wait-timeout) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; wait_timeout="$2"; shift 2 ;;
    --prune-images) prune=true; shift ;;
    --map-render-mode) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; map_render_mode="$2"; shift 2 ;;
    --map-render-mode=*) map_render_mode="${1#*=}"; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "test-e2e: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done
[[ "$suite" =~ ^[a-z][a-z0-9_-]*$ ]] || { echo "test-e2e: invalid suite name '$suite'" >&2; exit 2; }
[[ "$wait_timeout" =~ ^[0-9]+$ ]] || { echo "test-e2e: --wait-timeout takes whole seconds" >&2; exit 2; }
case "$map_render_mode" in
  MapLibre|Leaflet|Canvas) ;;
  *) echo "test-e2e: --map-render-mode takes MapLibre, Leaflet or Canvas, not '$map_render_mode'" >&2; exit 2 ;;
esac
# The web service's GEOASSETS_MAP_RENDER_MODE (deploy/docker-compose.test.yaml).
export GEOASSETS_TEST_MAP_RENDER_MODE="$map_render_mode"

# ── Image tag (XD01-591) ────────────────────────────────────────────────────────────────────────────────────────────
# The checkout's physical path names its images: the path, unlike HEAD, tells two worktrees on one commit apart, keeps
# uncommitted changes out of another checkout's images, and needs no new tag (nor a rebuild) after a commit.
checkout="$(pwd -P)"
sha256_of() {
  if command -v sha256sum >/dev/null 2>&1; then printf '%s' "$1" | sha256sum; else printf '%s' "$1" | shasum -a 256; fi
}
if [[ -z "${GEOASSETS_TEST_IMAGE_TAG:-}" ]]; then
  slug="$(printf '%s' "${checkout##*/}" | tr '[:upper:]' '[:lower:]' | tr -c 'a-z0-9._-' '-' | cut -c1-40)"
  GEOASSETS_TEST_IMAGE_TAG="wt-${slug}-$(sha256_of "$checkout" | cut -c1-10)"
fi
[[ "$GEOASSETS_TEST_IMAGE_TAG" =~ ^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$ ]] \
  || { echo "test-e2e: GEOASSETS_TEST_IMAGE_TAG '$GEOASSETS_TEST_IMAGE_TAG' is not a valid image tag" >&2; exit 2; }
GEOASSETS_TEST_IMAGE_REVISION="${GEOASSETS_TEST_IMAGE_REVISION:-$(git rev-parse HEAD 2>/dev/null || echo unknown)}"
# Exported for Compose and for every suite that runs `docker compose … up` itself (tests/e2e/suites/perf.sh).
export GEOASSETS_TEST_IMAGE_TAG GEOASSETS_TEST_IMAGE_REVISION GEOASSETS_TEST_CHECKOUT="$checkout"
images=()
for name in tools server neutral-operator fieldservice gateway web; do images+=("geoassets-test/$name:$GEOASSETS_TEST_IMAGE_TAG"); done
label_checkout=org.geoassets.test.checkout
label_revision=org.opencontainers.image.revision

suite_script() { echo "$repo_root/tests/e2e/suites/$1.sh"; }

# The suites to run, decided before anything starts (a missing one is exit 6, without booting the stack).
suites=()
case "$suite" in
  smoke) suites=(smoke) ;;
  all)
    suites=(smoke)
    if [[ -d tests/e2e/suites ]]; then
      for script in tests/e2e/suites/*.sh; do
        [[ -e "$script" ]] || continue
        name="$(basename "$script" .sh)"
        [[ "$name" == "smoke" ]] || suites+=("$name")
      done
    fi
    if [[ -f tests/e2e/package.json && ! -e "$(suite_script playwright)" ]]; then suites+=(playwright); fi
    ;;
  playwright)
    if [[ -e "$(suite_script playwright)" || -f tests/e2e/package.json ]]; then
      suites=(playwright)
    else
      echo "test-e2e: suite 'playwright' is not present yet (no tests/e2e/suites/playwright.sh or tests/e2e/package.json; XD01-532)" >&2
      exit 6
    fi
    ;;
  *)
    if [[ -e "$(suite_script "$suite")" ]]; then
      suites=("$suite")
    else
      echo "test-e2e: suite '$suite' is not present (no tests/e2e/suites/${suite}.sh)" >&2
      exit 6
    fi
    ;;
esac

for tool in docker curl jq; do
  command -v "$tool" >/dev/null || { echo "test-e2e: '$tool' is not on the PATH" >&2; exit 3; }
done
docker info >/dev/null 2>&1 || { echo "test-e2e: the Docker daemon is not reachable" >&2; exit 3; }
docker compose version >/dev/null 2>&1 || { echo "test-e2e: 'docker compose' (v2) is not available" >&2; exit 3; }

# ── --prune-images ──────────────────────────────────────────────────────────────────────────────────────────────────
if $prune; then
  removed=0
  kept=0
  while read -r ref; do
    path="$(docker image inspect --format "{{index .Config.Labels \"$label_checkout\"}}" "$ref" 2>/dev/null || true)"
    if [[ -z "$path" || -d "$path" ]]; then kept=$((kept + 1)); continue; fi
    if docker image rm "$ref" >/dev/null; then
      echo "test-e2e: removed $ref (checkout $path is gone)" >&2
      removed=$((removed + 1))
    else
      echo "test-e2e: kept $ref (in use?)" >&2
      kept=$((kept + 1))
    fi
  done < <(docker image ls --filter 'reference=geoassets-test/*' --format '{{.Repository}}:{{.Tag}}' | grep -v ':<none>$' || true)
  # Untagged images that carry the label: replaced by a later build of their checkout (no tag can select them again).
  docker image prune --force --filter "label=$label_checkout" >&2
  echo "test-e2e: --prune-images removed $removed tag(s), kept $kept" >&2
  exit 0
fi

# ── --no-build: this checkout's images, never another's ─────────────────────────────────────────────────────────────
if ! $build; then
  missing=()
  for image in "${images[@]}"; do docker image inspect "$image" >/dev/null 2>&1 || missing+=("$image"); done
  if [[ ${#missing[@]} -gt 0 ]]; then
    echo "test-e2e: --no-build, but this checkout's images are missing: ${missing[*]}" >&2
    echo "test-e2e: build them first (scripts/test-e2e.sh without --no-build), or set GEOASSETS_TEST_IMAGE_TAG to a tag that exists" >&2
    exit 3
  fi
  built_from="$(docker image inspect --format "{{index .Config.Labels \"$label_revision\"}}" "${images[1]}")"
  if [[ "$built_from" != "$GEOASSETS_TEST_IMAGE_REVISION" ]]; then
    echo "test-e2e: warning — the images were built from ${built_from:-an unknown revision}, HEAD is $GEOASSETS_TEST_IMAGE_REVISION" >&2
  fi
fi

compose=(docker compose -p "$project" -f "$compose_file")
if $observability; then
  export COMPOSE_PROFILES=observability
  export E2E_OTLP_EXPORT=true
fi

rm -rf "$artifacts"
mkdir -p "$artifacts"
timings="$artifacts/timings.txt"
: > "$timings"
now() { date +%s; }
started_at="$(now)"
status=0

collect_artifacts() {
  echo "test-e2e: collecting artifacts into ${artifacts#"$repo_root"/}" >&2
  "${compose[@]}" ps -a > "$artifacts/ps.txt" 2>&1 || true
  mkdir -p "$artifacts/logs"
  local service
  for service in $("${compose[@]}" config --services 2>/dev/null); do
    "${compose[@]}" logs --no-color --timestamps "$service" > "$artifacts/logs/${service}.log" 2>&1 || true
  done
}

finish() {
  local code=$?
  [[ $status -ne 0 ]] || status=$code
  set +e
  if [[ $status -ne 0 ]]; then collect_artifacts; fi
  if $keep; then
    echo "test-e2e: --keep — the stack is still running. Tear it down with:" >&2
    echo "  docker compose -p $project -f $compose_file down -v --remove-orphans" >&2
    echo "test-e2e: a manual \`docker compose … up\` against it needs GEOASSETS_TEST_IMAGE_TAG=$GEOASSETS_TEST_IMAGE_TAG" >&2
  else
    local down_started
    down_started="$(now)"
    "${compose[@]}" --profile observability down -v --remove-orphans --timeout 20 > "$artifacts/down.log" 2>&1
    echo "teardown $(( $(now) - down_started ))s" >> "$timings"
  fi
  echo "total $(( $(now) - started_at ))s" >> "$timings"
  echo "test-e2e: $(tr '\n' ' ' < "$timings")" >&2
  exit "$status"
}
trap finish EXIT
trap 'status=130; exit 130' INT TERM

# ── Build ───────────────────────────────────────────────────────────────────────────────────────────────────────────
if $build; then
  echo "test-e2e: building the images (geoassets-test/*:$GEOASSETS_TEST_IMAGE_TAG, revision $GEOASSETS_TEST_IMAGE_REVISION)…" >&2
  build_started="$(now)"
  # One image at a time: five .NET publishes at once can exhaust a laptop Docker VM's memory.
  for service in pki server neutral-operator fieldservice gateway web; do
    if ! "${compose[@]}" build "$service" > "$artifacts/build-${service}.log" 2>&1; then
      echo "test-e2e: building '$service' failed (TestResults/e2e/build-${service}.log)" >&2
      status=4
      exit 4
    fi
  done
  echo "build $(( $(now) - build_started ))s" >> "$timings"
fi

# ── Boot ────────────────────────────────────────────────────────────────────────────────────────────────────────────
echo "test-e2e: starting the stack (project $project)…" >&2
boot_started="$(now)"
if ! "${compose[@]}" up -d --no-build --wait --wait-timeout "$wait_timeout" > "$artifacts/up.log" 2>&1; then
  echo "test-e2e: the stack did not come up healthy (TestResults/e2e/up.log, logs/)" >&2
  tail -n 20 "$artifacts/up.log" >&2 || true
  status=5
  exit 5
fi
echo "boot $(( $(now) - boot_started ))s" >> "$timings"
"${compose[@]}" ps > "$artifacts/ps-healthy.txt" 2>&1 || true
# What each container runs: service, image, the image's revision and checkout labels (XD01-591).
"${compose[@]}" ps -a -q | xargs docker inspect --format "{{index .Config.Labels \"com.docker.compose.service\"}} {{.Config.Image}} {{index .Config.Labels \"$label_revision\"}} {{index .Config.Labels \"$label_checkout\"}}" \
  2>/dev/null | sort > "$artifacts/images.txt" || true
echo "test-e2e: images geoassets-test/*:$GEOASSETS_TEST_IMAGE_TAG ($(awk '$2 ~ /^geoassets-test\// { print $3 }' "$artifacts/images.txt" | sort -u | tr '\n' ' ' | sed 's/ $//'))" >&2

# The stack's CA (the IdP's TLS certificate is signed by it): for curl, Node (NODE_EXTRA_CA_CERTS) and k6.
"${compose[@]}" cp idp:/pki/ca.crt "$artifacts/idp-ca.crt" >/dev/null 2>&1 || { status=5; echo "test-e2e: cannot read the stack CA" >&2; exit 5; }

# ── Suites ──────────────────────────────────────────────────────────────────────────────────────────────────────────
export E2E_GATEWAY_URL=http://localhost:18090
export E2E_WEB_URL=http://localhost:18081
export E2E_IDP_URL=https://localhost:18085
export E2E_IDP_TENANT_ID=e2e00000-0000-4000-8000-000000000531
export E2E_IDP_AUTHORITY="$E2E_IDP_URL/$E2E_IDP_TENANT_ID"
export E2E_TOKEN_ENDPOINT="$E2E_IDP_AUTHORITY/oauth2/v2.0/token"
export E2E_IDP_CA_CERT="$artifacts/idp-ca.crt"
export NODE_EXTRA_CA_CERTS="$E2E_IDP_CA_CERT"
export E2E_CLIENT_ID=geoassets-e2e
export E2E_CLIENT_SECRET=geoassets-e2e-secret
export E2E_PASSWORD='E2e-Passw0rd!'
export E2E_SERVICE_CALLER_CLIENT_ID=a6000000-0000-4000-8000-000000000526
export E2E_SERVICE_CALLER_SECRET=geoassets-service-caller-secret
export E2E_WEB_CLIENT_ID=55555555-0000-4000-8000-000000000526
export E2E_KERNEL_SCOPE=api://11111111-0000-4000-8000-000000000526/access_as_user
export E2E_NEUTRAL_OPERATOR_SCOPE=api://22222222-0000-4000-8000-000000000526/access_as_user
export E2E_FIELD_SERVICE_SCOPE=api://44444444-0000-4000-8000-000000000526/access_as_user
export E2E_COMPOSE_PROJECT="$project"
export E2E_COMPOSE_FILE="$repo_root/$compose_file"
export E2E_ARTIFACTS_DIR="$artifacts"
export E2E_MAP_RENDER_MODE="$map_render_mode"

run_suite() {
  local name="$1"
  case "$name" in
    smoke) bash deploy/test/smoke/smoke.sh ;;
    playwright)
      if [[ -e "$(suite_script playwright)" ]]; then
        bash "$(suite_script playwright)"
      else
        (cd tests/e2e && npm ci && npx playwright test)
      fi
      ;;
    *) bash "$(suite_script "$name")" ;;
  esac
}

for name in "${suites[@]}"; do
  echo "test-e2e: suite '$name'…" >&2
  suite_started="$(now)"
  set +e
  run_suite "$name" 2>&1 | tee "$artifacts/suite-${name}.txt"
  rc=${PIPESTATUS[0]}
  set -e
  echo "suite-${name} $(( $(now) - suite_started ))s" >> "$timings"
  if [[ $rc -ne 0 ]]; then
    echo "test-e2e: suite '$name' failed (exit $rc)" >&2
    status=1
  fi
done

exit "$status"
