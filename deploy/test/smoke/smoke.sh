#!/usr/bin/env bash
# XD01-531: the smoke suite of the isolated test stack — bash, curl and jq against the running stack, through the
# published ports only (plus `docker compose exec` for the broker). Run by scripts/test-e2e.sh, which exports the E2E_*
# variables below; runnable on its own against a stack started with `scripts/test-e2e.sh --keep`.
#
# Prints one line per check (TAP-like `ok N - …` / `not ok N - …`) and exits 0 when every check passed, 1 otherwise.
# Written for bash 3.2 (macOS's /bin/bash) as well as Linux bash.
set -uo pipefail

: "${E2E_GATEWAY_URL:=http://localhost:18090}"
: "${E2E_WEB_URL:=http://localhost:18081}"
: "${E2E_IDP_URL:=https://localhost:18085}"
: "${E2E_IDP_TENANT_ID:=e2e00000-0000-4000-8000-000000000531}"
: "${E2E_IDP_CA_CERT:?set E2E_IDP_CA_CERT to the stack CA certificate (scripts/test-e2e.sh extracts it)}"
: "${E2E_CLIENT_ID:=geoassets-e2e}"
: "${E2E_CLIENT_SECRET:=geoassets-e2e-secret}"
: "${E2E_PASSWORD:=E2e-Passw0rd!}"
: "${E2E_SERVICE_CALLER_CLIENT_ID:=a6000000-0000-4000-8000-000000000526}"
: "${E2E_SERVICE_CALLER_SECRET:=geoassets-service-caller-secret}"

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
compose=(docker compose -p geoassets-test -f "$repo_root/deploy/docker-compose.test.yaml")
token_endpoint="${E2E_IDP_URL%/}/${E2E_IDP_TENANT_ID}/oauth2/v2.0/token"
issuer="https://localhost:18085/${E2E_IDP_TENANT_ID}/v2.0"

kernel_api=11111111-0000-4000-8000-000000000526
neutral_operator_api=22222222-0000-4000-8000-000000000526
field_service_api=44444444-0000-4000-8000-000000000526

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
passed=0
failed=0

ok() {
  passed=$((passed + 1))
  echo "ok $((passed + failed)) - $1"
}

not_ok() {
  failed=$((failed + 1))
  echo "not ok $((passed + failed)) - $1"
  if [[ -n "${2:-}" ]]; then echo "#   $2"; fi
}

# expect_status <description> <expected status regex> <curl args…>: the body is kept in $work/body.
expect_status() {
  local description="$1" expected="$2"
  shift 2
  local status
  status="$(curl -sS -o "$work/body" -w '%{http_code}' --max-time 30 "$@" 2>"$work/curl.err")" || status="000"
  if [[ "$status" =~ ^(${expected})$ ]]; then
    ok "$description ($status)"
    return 0
  fi
  not_ok "$description" "expected ${expected}, got ${status}: $(head -c 300 "$work/body" 2>/dev/null) $(cat "$work/curl.err")"
  return 1
}

# expect_body <description> <jq filter that must be true on $work/body>
expect_body() {
  if jq -e "$2" "$work/body" >/dev/null 2>&1; then
    ok "$1"
  else
    not_ok "$1" "jq '$2' failed on: $(head -c 300 "$work/body")"
  fi
}

jwt_claims() {
  jq -R 'split(".")[1] | gsub("-"; "+") | gsub("_"; "/")
         | (. + (((4 - (length % 4)) % 4) as $n | if $n > 0 then "=" * $n else "" end)) | @base64d | fromjson'
}

# token <grant args…>: the access token, or empty.
token() {
  curl -sS --max-time 30 --cacert "$E2E_IDP_CA_CERT" "$token_endpoint" "$@" 2>/dev/null | jq -r '.access_token // empty' 2>/dev/null
}

# A persona's token from the password grant (the non-interactive path of the E2E suites and k6).
user_token() {
  token --data-urlencode grant_type=password \
    --data-urlencode "client_id=${E2E_CLIENT_ID}" \
    --data-urlencode "client_secret=${E2E_CLIENT_SECRET}" \
    --data-urlencode "username=$1" \
    --data-urlencode "password=${E2E_PASSWORD}" \
    --data-urlencode "scope=api://$2/access_as_user"
}

echo "# GeoAssets test stack smoke suite"

# ── The web app's settings template override still carries every key of the image's own. ─────────────────────────────
template_keys() {
  jq -r '[paths(scalars) | map(tostring) | join(":")] | .[]' "$1" | sed -E 's/:[0-9]+(:|$)/:#\1/g' | sort -u
}
template_keys "$repo_root/apps/GeoAssets.Web/appsettings.Production.json.template" > "$work/keys.image"
template_keys "$repo_root/deploy/test/web/appsettings.Production.json.template" > "$work/keys.test"
missing_keys="$(comm -23 "$work/keys.image" "$work/keys.test" | tr '\n' ' ')"
if [[ -z "${missing_keys// /}" ]]; then
  ok "deploy/test/web settings override keeps every key of the image's template"
else
  not_ok "deploy/test/web settings override keeps every key of the image's template" "missing: ${missing_keys}"
fi

# ── Identity provider: discovery and one token per persona. ───────────────────────────────────────────────────────────
expect_status "IdP metadata at the Entra-shaped path" 200 --cacert "$E2E_IDP_CA_CERT" \
  "${E2E_IDP_URL%/}/${E2E_IDP_TENANT_ID}/v2.0/.well-known/openid-configuration" \
  && expect_body "IdP issuer is ${issuer}" ".issuer == \"${issuer}\""

# name|username|api|organization (empty = none)
personas="kernel_admin|kernel-admin|${kernel_api}|
cemar_operator|cemar-operator|${kernel_api}|c0000000-0000-4000-8000-000000000526
coelba_operator|coelba-operator|${kernel_api}|c1000000-0000-4000-8000-000000000526
neutral_operator_reviewer|neutral-operator-reviewer|${neutral_operator_api}|c2000000-0000-4000-8000-000000000526
field_service_contractor|field-service-contractor|${field_service_api}|c3000000-0000-4000-8000-000000000526
unauthorized_caller|unauthorized-caller|${kernel_api}|"
while IFS='|' read -r var username api organization; do
  value="$(user_token "$username" "$api")"
  if [[ -n "$value" ]]; then
    printf '%s' "$value" > "$work/token.${var}"
    claims="$(printf '%s' "$value" | jwt_claims)"
    if jq -e --arg iss "$issuer" --arg aud "$api" --arg org "$organization" \
      '.iss == $iss and .aud == $aud and (.oid | length) == 36 and (if $org == "" then .org_id == null else .org_id == $org end)' \
      <<<"$claims" >/dev/null; then
      ok "token for ${username} (aud ${api}, roles $(jq -c '.roles // []' <<<"$claims"))"
    else
      not_ok "token for ${username} carries the persona's claims" "$claims"
    fi
  else
    : > "$work/token.${var}"
    not_ok "token for ${username}" "no access_token from ${token_endpoint}"
  fi
done <<<"$personas"

service_caller="$(token --data-urlencode grant_type=client_credentials \
  --data-urlencode "client_id=${E2E_SERVICE_CALLER_CLIENT_ID}" \
  --data-urlencode "client_secret=${E2E_SERVICE_CALLER_SECRET}" \
  --data-urlencode "scope=api://${kernel_api}/.default")"
if [[ -n "$service_caller" ]] \
  && printf '%s' "$service_caller" | jwt_claims | jq -e '.roles == "GeoAssets.ServiceCaller" and .idtyp == "app"' >/dev/null; then
  ok "GeoAssets.ServiceCaller token (client credentials, Entra token path)"
else
  not_ok "GeoAssets.ServiceCaller token (client credentials, Entra token path)"
fi

bearer() { printf 'Authorization: Bearer %s' "$(cat "$work/token.$1")"; }

# ── Gateway, kernel, silos. ───────────────────────────────────────────────────────────────────────────────────────────
expect_status "gateway /healthz" 200 "${E2E_GATEWAY_URL}/healthz"

expect_status "kernel /api/identity/me as the kernel admin" 200 -H "$(bearer kernel_admin)" "${E2E_GATEWAY_URL}/api/identity/me" \
  && expect_body "kernel admin holds organizations:edit" 'tostring | test("organizations:edit")'

expect_status "kernel /api/identity/me as the CEMAR operator" 200 -H "$(bearer cemar_operator)" "${E2E_GATEWAY_URL}/api/identity/me" \
  && expect_body "the CEMAR operator's organization is CEMAR (membership)" 'tostring | test("c0000000-0000-4000-8000-000000000526")'

expect_status "kernel /tiles/style.json as the CEMAR operator" 200 -H "$(bearer cemar_operator)" "${E2E_GATEWAY_URL}/tiles/style.json" \
  && expect_body "kernel style.json is a MapLibre v8 style" '.version == 8 and (.sources | type == "object")'

expect_status "CEMAR silo /silos/cemar.local/tiles/style.json as the CEMAR operator" 200 -H "$(bearer cemar_operator)" \
  "${E2E_GATEWAY_URL}/silos/cemar.local/tiles/style.json" \
  && expect_body "CEMAR silo tile URLs are under /silos/cemar.local/ (forwarded prefix trusted)" \
    '[.sources[] | (.tiles // [])[]] | length > 0 and all(test("/silos/cemar.local/tiles/"))'

expect_status "CEMAR silo features of the seeded box (X-Tenant-Domain cemar.local)" 200 -H "$(bearer cemar_operator)" \
  -H "X-Tenant-Domain: cemar.local" \
  "${E2E_GATEWAY_URL}/api/geoassets/features/bounds?minLon=-44.31&minLat=-2.54&maxLon=-44.29&maxLat=-2.52" \
  && expect_body "the CEMAR silo answers its 5 seeded poles" '[.. | objects | .id? // empty | select(startswith("e2e-cemar-pole-"))] | unique | length == 5'

expect_status "COELBA silo style.json refuses the unauthorized caller" "401|403" -H "$(bearer unauthorized_caller)" \
  "${E2E_GATEWAY_URL}/silos/coelba.local/tiles/style.json"
expect_status "kernel /tiles/style.json refuses the unauthorized caller" "401|403" -H "$(bearer unauthorized_caller)" \
  "${E2E_GATEWAY_URL}/tiles/style.json"
expect_status "kernel refuses a request without a token" 401 "${E2E_GATEWAY_URL}/api/identity/me"

# ── Vertical hosts through the gateway. ───────────────────────────────────────────────────────────────────────────────
expect_status "NeutralOperator order types as its reviewer (own audience, forwarded to the kernel)" 200 \
  -H "$(bearer neutral_operator_reviewer)" "${E2E_GATEWAY_URL}/api/v/neutral-operator/workflow/order-types"
# NeutralOperator.Server registered its order types with the kernel and, through the gateway, with each silo — as the
# GeoAssets.ServiceCaller app (client credentials from the IdP, accepted by all three kernels).
for domain in "" cemar.local coelba.local; do
  expect_status "order-type registry of ${domain:-the shared kernel}" 200 -H "$(bearer cemar_operator)" \
    ${domain:+-H "X-Tenant-Domain: ${domain}"} "${E2E_GATEWAY_URL}/api/registry/order-types" \
    && expect_body "NeutralOperator is registered with ${domain:-the shared kernel}" 'any(.[]; .verticalId == "neutral-operator")'
done

# ── Web app. ──────────────────────────────────────────────────────────────────────────────────────────────────────────
expect_status "web index.html on ${E2E_WEB_URL}" 200 "${E2E_WEB_URL}/" \
  && { grep -qi "blazor" "$work/body" && ok "web index.html boots Blazor" || not_ok "web index.html boots Blazor"; }
expect_status "web appsettings.Production.json rendered for the test IdP" 200 "${E2E_WEB_URL}/appsettings.Production.json" \
  && expect_body "web settings: IdP authority, known authority, gateway, ${E2E_MAP_RENDER_MODE:-MapLibre}" \
    '.AzureAdCiam.Authority == "https://localhost:18085/e2e00000-0000-4000-8000-000000000531"
     and .AzureAdCiam.KnownAuthorities == ["localhost:18085"]
     and .GeoAssetsServer.BaseUrl == "http://localhost:18090" and .MapInterop.RenderMode == "'"${E2E_MAP_RENDER_MODE:-MapLibre}"'"'

# ── Broker. ───────────────────────────────────────────────────────────────────────────────────────────────────────────
if "${compose[@]}" exec -T redpanda rpk topic list > "$work/topics" 2>&1 && grep -q "geoassets.workflow" "$work/topics"; then
  ok "Redpanda: topic geoassets.workflow"
else
  not_ok "Redpanda: topic geoassets.workflow" "$(tr '\n' ' ' < "$work/topics")"
fi
# XD01-585: the dead-letter topic exists, with the topic's partitions.
dlq_partitions="$(awk '$1 == "geoassets.workflow.dlq" { print $2 }' "$work/topics")"
if [[ -n "$dlq_partitions" && "$dlq_partitions" == "$(awk '$1 == "geoassets.workflow" { print $2 }' "$work/topics")" ]]; then
  ok "Redpanda: dead-letter topic geoassets.workflow.dlq with the topic's partitions"
else
  not_ok "Redpanda: dead-letter topic geoassets.workflow.dlq with the topic's partitions" "$(tr '\n' ' ' < "$work/topics")"
fi
if "${compose[@]}" exec -T redpanda rpk group list > "$work/groups" 2>&1 \
  && grep -q "geoassets-test-kernel" "$work/groups" && grep -q "geoassets-silo-cemar" "$work/groups" \
  && grep -q "geoassets-silo-coelba" "$work/groups" && grep -q "geoassets-test-neutral-operator" "$work/groups"; then
  ok "Redpanda: the kernel, both silos and NeutralOperator consume in groups of their own"
else
  not_ok "Redpanda: the kernel, both silos and NeutralOperator consume in groups of their own" "$(tr '\n' ' ' < "$work/groups")"
fi

echo "1..$((passed + failed))"
echo "# passed ${passed}, failed ${failed}"
[[ $failed -eq 0 ]]
