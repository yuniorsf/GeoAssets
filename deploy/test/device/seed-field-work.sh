#!/usr/bin/env bash
# XD01-656: the field-work orders a device acceptance run needs, created through the running E2E stack's own APIs (never
# raw SQL), so the workflow's rules apply. Idempotent: run it as often as you like, it adds nothing twice.
#
#   deploy/test/device/seed-field-work.sh
#
# What it leaves in the stack:
#   1. An organization grant (kernel, as the ServiceCaller): the FieldService contractor may view, accept, execute and complete
#      CEMAR's `field-work` service orders.
#   2. Two CEMAR `field-work` orders (SAP PM webhook, as cemar-operator; deduplicated on their notification ids) on the
#      kernel's shared poles e2e-kernel-pole-001/002, moved Pending → Scheduled and dispatched to the contractor's
#      technician field-service-contractor (contractor-dispatch, once the grant has reached FieldService's mirror).
#   3. One `ftth-drop-install` order of the contractor (ISP webhook, provider IXC, as field-service-contractor), found
#      again by its subscriber id.
#
# Environment (defaults: the test stack of deploy/test/README.md):
#   E2E_GATEWAY_URL     http://localhost:18090
#   E2E_TOKEN_ENDPOINT  https://localhost:18085/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token
#   E2E_IDP_CA_CERT     TestResults/e2e/idp-ca.crt (written by scripts/test-e2e.sh)
#   E2E_CLIENT_ID, E2E_CLIENT_SECRET, E2E_PASSWORD   the password-grant client and the personas' test password
#
# Exit codes: 0 seeded (or already seeded), 1 a call failed (its response is printed), 3 curl or jq missing.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"

gateway="${E2E_GATEWAY_URL:-http://localhost:18090}"
token_endpoint="${E2E_TOKEN_ENDPOINT:-https://localhost:18085/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token}"
ca_cert="${E2E_IDP_CA_CERT:-$repo_root/TestResults/e2e/idp-ca.crt}"
client_id="${E2E_CLIENT_ID:-geoassets-e2e}"
client_secret="${E2E_CLIENT_SECRET:-geoassets-e2e-secret}"
password="${E2E_PASSWORD:-E2e-Passw0rd!}"

readonly kernel_scope="api://11111111-0000-4000-8000-000000000526"
readonly field_service_scope="api://44444444-0000-4000-8000-000000000526/access_as_user"
readonly service_caller_id="a6000000-0000-4000-8000-000000000526"
readonly service_caller_secret="geoassets-service-caller-secret"
readonly cemar_org="c0000000-0000-4000-8000-000000000526"
readonly contractor_org="c3000000-0000-4000-8000-000000000526"
readonly technician_oid="a4000000-0000-4000-8000-000000000526"
readonly ftth_subscriber="E2E-DEVICE-SUB-001"
readonly mirror_wait_seconds=90

for tool in curl jq; do
  command -v "$tool" >/dev/null 2>&1 || { echo "seed-field-work: $tool is not on the PATH" >&2; exit 3; }
done

log() { echo "seed-field-work: $*" >&2; }

# One gateway call; prints the body, then the HTTP status on its own last line.
call() {
  local method="$1" url="$2" token="$3" body="${4:-}"
  local args=(-sS -X "$method" -H "Authorization: Bearer $token" -H 'Accept: application/json' -w '\n%{http_code}')
  [[ -n "$body" ]] && args+=(-H 'Content-Type: application/json' --data "$body")
  curl "${args[@]}" "$url"
}

# Splits call's output into $response_body and $response_status.
request() {
  local out
  out="$(call "$@")"
  response_status="${out##*$'\n'}"
  response_body="${out%$'\n'*}"
}

expect_2xx() {
  if [[ "$response_status" != 2* ]]; then
    log "$1 failed: HTTP $response_status"
    echo "$response_body" >&2
    exit 1
  fi
}

user_token() {
  curl -sS --fail-with-body --cacert "$ca_cert" "$token_endpoint" \
    --data-urlencode grant_type=password --data-urlencode "client_id=$client_id" \
    --data-urlencode "client_secret=$client_secret" --data-urlencode "username=$1" \
    --data-urlencode "password=$password" --data-urlencode "scope=$2" | jq -er .access_token
}

service_caller_token() {
  curl -sS --fail-with-body --cacert "$ca_cert" "$token_endpoint" \
    --data-urlencode grant_type=client_credentials --data-urlencode "client_id=$service_caller_id" \
    --data-urlencode "client_secret=$service_caller_secret" --data-urlencode "scope=$kernel_scope/.default" | jq -er .access_token
}

grant_contractor() {
  local token body
  token="$(service_caller_token)"
  body="$(jq -nc --arg grantee "$contractor_org" --arg resource "$cemar_org" '{
    key: { granteeOrganizationId: $grantee, resourceOrganizationId: $resource, resourceType: "ServiceOrder", scopeId: null },
    allowedActions: ["serviceorders:view", "serviceorders:accept", "serviceorders:execute", "serviceorders:complete"],
    requiredRole: null, expiresAt: null, grantedBy: "maui-device-e2e", orderTypeIds: ["field-work"] }')"
  request PUT "$gateway/api/identity/organization-grants" "$token" "$body"
  expect_2xx "the contractor's grant on CEMAR's field-work orders"
  log "grant: $(jq -r '.outcome // "upserted"' <<<"$response_body")"
}

# Prints the CEMAR field-work order titled $1 as JSON, or nothing.
find_cemar_order() {
  request GET "$gateway/api/field-service/orders?pageSize=100" "$cemar_token"
  expect_2xx "listing CEMAR's field-work orders"
  jq -c --arg title "$1" '[.items[] | select(.title == $title)] | first // empty' <<<"$response_body"
}

spawn_cemar_order() {
  local number="$1" pole="$2" notification="$3" title="$4" payload body
  payload="$(jq -nc --arg pole "$pole" --arg number "$number" --arg title "$title" --arg notification "$notification" '{
    FunctionalLocation: $pole, OrderNumber: $number, ShortText: $title, ServiceCategory: "E2E",
    TerritorialSetting: "Urban", NotificationId: $notification, ReportedAt: "2026-12-12T12:00:00Z" }')"
  body="$(jq -nc --arg payload "$payload" '{ payloadJson: $payload }')"
  request POST "$gateway/api/field-service/sap-pm/webhooks/work-order-notification" "$cemar_token" "$body"
  expect_2xx "spawning $number"
}

transition() {
  local id="$1" status="$2" row_version="$3" body
  body="$(jq -nc --arg status "$status" --arg rv "$row_version" '{ newStatus: $status, rowVersion: $rv }')"
  request POST "$gateway/api/field-service/orders/$id/field-work-transition" "$cemar_token" "$body"
  expect_2xx "moving $id to $status"
}

# Dispatches once FieldService's grant mirror has the grant (its kernel sync polls every 15 s).
dispatch() {
  local id="$1" deadline=$((SECONDS + mirror_wait_seconds)) order body
  while :; do
    order="$(find_cemar_order "$2")"
    body="$(jq -nc --arg contractor "$contractor_org" --arg technician "$technician_oid" --argjson order "$order" '{
      contractorOrganizationId: $contractor, technicianUserId: $technician, rowVersion: $order.rowVersion }')"
    request POST "$gateway/api/field-service/orders/$id/contractor-dispatch" "$cemar_token" "$body"
    if [[ "$response_status" == 409 ]] && jq -e '.code == "field-work.contractor-not-granted"' <<<"$response_body" >/dev/null \
      && ((SECONDS < deadline)); then
      sleep 5
      continue
    fi
    expect_2xx "dispatching $id to the contractor"
    return
  done
}

seed_cemar_order() {
  local number="$1" pole="$2" notification="$3" title="E2E device field work $1" order id status
  order="$(find_cemar_order "$title")"
  if [[ -z "$order" ]]; then
    spawn_cemar_order "$number" "$pole" "$notification" "$title"
    order="$(find_cemar_order "$title")"
    [[ -n "$order" ]] || { log "$number was spawned but is not listed"; exit 1; }
  fi
  id="$(jq -r .id <<<"$order")"
  status="$(jq -r .status <<<"$order")"

  if [[ "$status" == Pending ]]; then
    transition "$id" Scheduled "$(jq -r .rowVersion <<<"$order")"
    status=Scheduled
  fi
  if [[ "$status" == Scheduled ]]; then
    dispatch "$id" "$title"
    status=Dispatched
  fi
  log "$number: $id ($status, technician $(jq -r '.assignedTo // "—"' <<<"$(find_cemar_order "$title")"))"
}

seed_ftth_order() {
  local token body existing
  token="$(user_token field-service-contractor "$field_service_scope")"
  request GET "$gateway/api/field-service/sync/service-orders?sinceUtc=2000-01-01T00:00:00Z" "$token"
  expect_2xx "pulling the contractor's orders"
  existing="$(jq -r --arg sub "$ftth_subscriber" \
    '[.[] | select(.orderTypeId == "ftth-drop-install" and .attributes.bssSubscriberId == $sub)] | first | .id // empty' <<<"$response_body")"
  if [[ -z "$existing" ]]; then
    body="$(jq -nc --arg sub "$ftth_subscriber" '{ providerId: "IXC", eventType: "order.spawn",
      payloadJson: ({ id_cliente: $sub, nome: "E2E Device Subscriber", endereco: "Esplanada dos Ministérios, Brasília",
                      id_plano: "E2E-500M" } | tojson) }')"
    request POST "$gateway/api/field-service/isp/webhooks/ingest" "$token" "$body"
    expect_2xx "spawning the FTTH order"
    log "ftth: created for $ftth_subscriber"
  else
    log "ftth: $existing (already there)"
  fi
}

[[ -f "$ca_cert" ]] || { log "no stack CA at $ca_cert — boot the stack with scripts/test-e2e.sh --keep first"; exit 1; }

grant_contractor
cemar_token="$(user_token cemar-operator "$field_service_scope")"
seed_cemar_order E2E-DEVICE-0001 e2e-kernel-pole-001 0e2e0656-0000-4000-8000-000000000001
seed_cemar_order E2E-DEVICE-0002 e2e-kernel-pole-002 0e2e0656-0000-4000-8000-000000000002
seed_ftth_order
log "done"
