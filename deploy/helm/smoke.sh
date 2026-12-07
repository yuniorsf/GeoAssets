#!/usr/bin/env bash
# XD01-557: the release's smoke check, after deploy/helm/release.sh — through the gateway, without a user token (the
# workflow has none), and in the cluster. Shared by .github/workflows/release.yml and scripts/release-local.sh.
#
#   deploy/helm/smoke.sh --gateway-url <url> [--web-url <url>] [--namespace <ns>] [--kube-context <ctx>]
#                        [--digests-dir <dir> | --tag <tag>]
#
# Through the gateway (each check retried for up to a minute, while load balancers pick up new pods):
#   GET /healthz                                     200  the gateway answers
#   GET /tiles/style.json                            401  the gateway's catch-all reached the shared kernel, which
#                                                         refuses a caller without a token (the gateway authorizes nothing:
#                                                         a 401 can only come from a backend)
#   GET /api/v/neutral-operator/workflow/service-orders  401  the route to NeutralOperator.Server reaches it (when released)
#   GET /api/field-service/sync/service-orders       401  the route to FieldService.Server reaches it (when released,
#                                                         XD01-617)
#   GET /silos/<domain>/tiles/style.json             401  for each silo release (its silo.tenantDomain, read from the
#                                                         deployed release): the gateway knows the silo and reached it
#   GET /silos/unknown-silo.invalid/tiles/style.json 404  the control: an unknown silo is the gateway's own 404, so the
#                                                         401s above came from the silos
#   GET <web-url>/                                   200  the Web client (with --web-url)
# In the cluster (--namespace):
#   - every Deployment of the releases has rolled out: generation observed, every replica updated and available;
#   - every container of those Deployments runs the released image: <…>@<digest> of --digests-dir, or <…>:<tag>;
#   - every pod is Ready (a completed migration Job's pod and a replaced pod still terminating excepted) —
#     NeutralOperator.Server's readiness probe is its /readyz, so Ready means the kernel accepted its registration, and
#     FieldService.Server's, so Ready means the kernel answers its identity sync;
#   - no gateway pod logged "Token validation is not configured": its CIAM tenant is set, so rate limits key on validated
#     tokens (CIAM model (b) check 1, XD01-572).
#
# With a user token the tile style itself would answer 200; that is the release runbook's manual check, not this script's.
# Writes a Markdown table to $GITHUB_STEP_SUMMARY when set.
#
# Exit codes: 0 every check passed; 2 usage; 3 a missing tool; 6 a check failed.
set -euo pipefail

gateway_url=""
web_url=""
namespace=geoassets
context=""
digests_dir=""
tag=""
attempts=12
interval=5
# The gateway's startup warning when its CIAM tenant is unset (GatewayRateLimitPartitioning; pinned by
# tests/GeoAssets.Gateway.Tests/RateLimits/SmokeTokenValidationWarningTests.cs).
token_validation_warning='Token validation is not configured'

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

need_value() { [[ $# -ge 2 && -n "$2" ]] || { echo "smoke: $1 needs a value" >&2; exit 2; }; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --gateway-url) need_value "$@"; gateway_url="${2%/}"; shift 2 ;;
    --web-url) need_value "$@"; web_url="${2%/}"; shift 2 ;;
    --namespace) need_value "$@"; namespace="$2"; shift 2 ;;
    --kube-context) need_value "$@"; context="$2"; shift 2 ;;
    --digests-dir) need_value "$@"; digests_dir="$2"; shift 2 ;;
    --tag) need_value "$@"; tag="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "smoke: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done
[[ -n "$gateway_url" ]] || { usage >&2; exit 2; }
for tool in curl kubectl helm jq; do
  command -v "$tool" >/dev/null 2>&1 || { echo "smoke: $tool is not on the PATH" >&2; exit 3; }
done

k() {
  if [[ -n "$context" ]]; then kubectl --context "$context" "$@"; else kubectl "$@"; fi
}
h() {
  if [[ -n "$context" ]]; then helm --kube-context "$context" "$@"; else helm "$@"; fi
}

failures=0
summary=()
record() {
  local outcome="$1" description="$2" detail="$3"
  if [[ "$outcome" == ok ]]; then
    printf '  ok   %-66s %s\n' "$description" "$detail"
  else
    printf '  FAIL %-66s %s\n' "$description" "$detail" >&2
    failures=$((failures + 1))
  fi
  summary+=("| $outcome | $description | $detail |")
}

# curl's --resolve for a *.localhost host (kind's ingress), which not every resolver maps to the loopback address.
resolve_args() {
  local url="$1" rest host port
  rest="${url#*://}"
  rest="${rest%%/*}"
  host="${rest%%:*}"
  if [[ "$rest" == *:* ]]; then port="${rest##*:}"; elif [[ "$url" == https://* ]]; then port=443; else port=80; fi
  if [[ "$host" == *.localhost ]]; then
    printf -- '--resolve\n%s:%s:127.0.0.1\n' "$host" "$port"
  fi
}

expect() {
  local description="$1" expected="$2" url="$3" status="" attempt resolve=()
  while IFS= read -r line; do [[ -z "$line" ]] || resolve+=("$line"); done < <(resolve_args "$url")
  for ((attempt = 1; attempt <= attempts; attempt++)); do
    status="$(curl -s -o /dev/null -w '%{http_code}' --max-time 20 ${resolve[@]+"${resolve[@]}"} "$url" || true)"
    [[ "$status" != "$expected" ]] || break
    [[ "$attempt" -eq "$attempts" ]] || sleep "$interval"
  done
  if [[ "$status" == "$expected" ]]; then
    record ok "$description" "$status"
  else
    record FAIL "$description" "$status (expected $expected)"
  fi
}

echo "[smoke] through the gateway $gateway_url"
expect "gateway: GET /healthz" 200 "$gateway_url/healthz"
expect "kernel via gateway: GET /tiles/style.json, no token" 401 "$gateway_url/tiles/style.json"

releases="$(h list -n "$namespace" -o json | jq -r '.[] | select(.status == "deployed") | .name')"
if grep -qxF neutral-operator <<< "$releases"; then
  expect "neutral-operator via gateway: GET /api/v/neutral-operator/workflow/service-orders, no token" 401 \
    "$gateway_url/api/v/neutral-operator/workflow/service-orders"
fi
if grep -qxF field-service <<< "$releases"; then
  expect "field-service via gateway: GET /api/field-service/sync/service-orders, no token" 401 \
    "$gateway_url/api/field-service/sync/service-orders"
fi
silo_count=0
for release in $(h list -n "$namespace" -o json | jq -r '.[] | select(.chart | startswith("geoassets-kernel-")) | .name'); do
  domain="$(h get values "$release" -n "$namespace" -a -o json | jq -r '.silo.tenantDomain // ""')"
  [[ -n "$domain" ]] || continue
  silo_count=$((silo_count + 1))
  expect "silo $release via gateway: GET /silos/$domain/tiles/style.json, no token" 401 \
    "$gateway_url/silos/$domain/tiles/style.json"
done
expect "gateway: an unknown silo's /silos/… path (control)" 404 "$gateway_url/silos/unknown-silo.invalid/tiles/style.json"
if [[ -n "$web_url" ]]; then
  expect "web: GET /" 200 "$web_url/"
fi

echo "[smoke] in the cluster, namespace $namespace ($silo_count silo(s))"
deployments="$(k get deployments -n "$namespace" -l app.kubernetes.io/part-of=geoassets,app.kubernetes.io/managed-by=Helm -o json)"
[[ "$(jq '.items | length' <<< "$deployments")" -gt 0 ]] || record FAIL "Deployments of the releases" "none found"
not_rolled_out="$(jq -r '.items[] | select(
    (.status.observedGeneration // 0) < .metadata.generation
    or (.status.updatedReplicas // 0) != .spec.replicas
    or (.status.availableReplicas // 0) != .spec.replicas
    or (.status.replicas // 0) != .spec.replicas) | .metadata.name' <<< "$deployments")"
if [[ -z "$not_rolled_out" ]]; then
  record ok "every Deployment rolled out" "$(jq -r '[.items[].metadata.name] | join(", ")' <<< "$deployments")"
else
  record FAIL "every Deployment rolled out" "not: $(tr '\n' ' ' <<< "$not_rolled_out")"
fi

if [[ -n "$digests_dir" || -n "$tag" ]]; then
  if [[ -n "$digests_dir" ]]; then
    suffixes="$(for file in "$digests_dir"/*; do printf '@%s\n' "$(tr -d '[:space:]' < "$file")"; done)"
    what="a released digest"
  else
    suffixes=":$tag"
    what="tag $tag"
  fi
  other_images="$(jq -r --arg suffixes "$suffixes" '($suffixes | split("\n") | map(select(length > 0))) as $s
    | .items[] | .metadata.name as $d | .spec.template.spec.containers[]
    | select(.image as $i | ($s | any(. as $x | $i | endswith($x))) | not) | "\($d): \(.image)"' <<< "$deployments")"
  if [[ -z "$other_images" ]]; then
    record ok "every container runs the released images" "$what"
  else
    record FAIL "every container runs the released images ($what)" "$(tr '\n' ' ' <<< "$other_images")"
  fi
fi

# A previous ReplicaSet's pod still terminating (its preStop pause) is on its way out, not a failure.
pods="$(k get pods -n "$namespace" -o json | jq '[.items[] | select(.metadata.deletionTimestamp == null)]')"
not_ready="$(jq -r '.[] | select(.status.phase != "Succeeded")
  | select(([.status.conditions[]? | select(.type == "Ready" and .status == "True")] | length) == 0) | .metadata.name' <<< "$pods")"
if [[ -z "$not_ready" ]]; then
  record ok "every pod Ready (neutral-operator, field-service: /readyz)" "$(jq '[.[] | select(.status.phase == "Running")] | length' <<< "$pods") running"
else
  record FAIL "every pod Ready" "not: $(tr '\n' ' ' <<< "$not_ready")"
fi

# CIAM model (b) check 1 (XD01-572, docs/runbooks/ciam-model-b-rollout.md): a gateway released without its CIAM tenant
# (azureAdCiam.instance/tenantId, HELM_VALUES_GATEWAY) runs, but keys rate limits on unvalidated token claims and says so
# once, at startup. The current pods' logs only (a terminating one is excepted above); the logs are read before grep, so
# a match is never lost to pipefail.
gateway_pods="$(jq -r '.[] | select(.metadata.labels["app.kubernetes.io/name"] == "geoassets-gateway") | .metadata.name' <<< "$pods")"
if [[ -n "$gateway_pods" ]]; then
  unvalidated=()
  for pod in $gateway_pods; do
    pod_logs="$(k logs -n "$namespace" "$pod" --all-containers 2>/dev/null || true)"
    if grep -qF "$token_validation_warning" <<< "$pod_logs"; then unvalidated+=("$pod"); fi
  done
  if [[ ${#unvalidated[@]} -eq 0 ]]; then
    record ok "gateway validates tokens (no '$token_validation_warning' warning)" "$(wc -w <<< "$gateway_pods" | tr -d ' ') pod(s)"
  else
    record FAIL "gateway validates tokens: set azureAdCiam.instance/tenantId (HELM_VALUES_GATEWAY)" \
      "warned: ${unvalidated[*]}"
  fi
fi

if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then
  {
    echo "### Smoke check ($namespace, gateway $gateway_url)"
    echo ""
    echo "| Result | Check | Detail |"
    echo "|---|---|---|"
    printf '%s\n' "${summary[@]}"
  } >> "$GITHUB_STEP_SUMMARY"
fi

if [[ "$failures" -ne 0 ]]; then
  echo "[smoke] $failures check(s) failed" >&2
  exit 6
fi
echo "[smoke] every check passed"
