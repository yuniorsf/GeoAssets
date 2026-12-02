#!/usr/bin/env bash
# Registers a silo's owning organization in the shared kernel under the same id (XD01-518, ADR-003 D4): a distributor has
# one organization id in the kernel and in its silo, so an order on the silo's features, the silo's target ledger, the
# occupancy keys and the write-back batch all name the same organization.
#
# For a silo provisioned before XD01-518, whose organization was minted by the silo itself. A new silo is provisioned the
# other way round: create the organization in the kernel first, then in the silo with that id (README, "Create the company
# organization").
#
# Reads the organization from the silo (name, slug, description, active) and creates it in the kernel with the silo's id.
# Re-runnable: an organization the kernel already has under that id is left as it is.
#
# Usage, from anywhere in the repo checkout:
#   TOKEN=<GeoAssets.ServiceCaller token> deploy/distributor-silo/register-organization-in-kernel.sh <company>   e.g. coelba
#
# Environment:
#   TOKEN        required: a GeoAssets.ServiceCaller access token (README, "Create the company organization"); never printed
#   ENV_FILE     the silo env file holding SILO_ORGANIZATION_ID and SILO_PORT   (default: deploy/distributor-silo/<company>.env)
#   KERNEL_URL   the shared kernel's root                                       (default: http://127.0.0.1:8080)
#   SILO_URL     the silo's root                                                (default: http://127.0.0.1:<SILO_PORT>)
#
# Requires curl and jq.
set -euo pipefail

usage() {
  echo "Usage: TOKEN=<service caller token> $0 <company>   (e.g. coelba)" >&2
  exit 1
}

[[ $# -eq 1 ]] || usage
company="$1"
[[ "$company" =~ ^[a-z][a-z0-9_]{0,39}$ ]] || usage
[[ -n "${TOKEN:-}" ]] || { echo "TOKEN is not set: a GeoAssets.ServiceCaller access token is required." >&2; exit 2; }
command -v curl >/dev/null || { echo "curl is not on the PATH." >&2; exit 2; }
command -v jq >/dev/null || { echo "jq is not on the PATH." >&2; exit 2; }

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
env_file="${ENV_FILE:-$script_dir/${company}.env}"
[[ -r "$env_file" ]] || { echo "Cannot read $env_file (set ENV_FILE)." >&2; exit 2; }

env_value() {
  local value
  value="$(sed -n "s/^[[:space:]]*$1[[:space:]]*=[[:space:]]*//p" "$env_file" | tail -n 1)"
  value="${value%$'\r'}"
  if [[ "$value" == \"*\" || "$value" == \'*\' ]]; then value="${value:1:${#value}-2}"; fi
  printf '%s' "$value"
}

organization_id="$(env_value SILO_ORGANIZATION_ID)"
[[ "$organization_id" =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] \
  || { echo "SILO_ORGANIZATION_ID in $env_file is not a GUID." >&2; exit 2; }
silo_port="$(env_value SILO_PORT)"
silo_url="${SILO_URL:-http://127.0.0.1:${silo_port:-8180}}"
kernel_url="${KERNEL_URL:-http://127.0.0.1:8080}"

# The bearer header goes to curl through a file descriptor, so the token never appears on a command line.
call() {
  curl -sS -o "$response_body" -w '%{http_code}' -H @<(printf 'Authorization: Bearer %s\n' "$TOKEN") "$@"
}
response_body="$(mktemp)"
trap 'rm -f "$response_body"' EXIT

status="$(call "${silo_url%/}/api/identity/organizations/${organization_id}")"
[[ "$status" == "200" ]] || { echo "The silo at $silo_url answered $status for organization $organization_id." >&2; exit 3; }
organization="$(jq -c --arg id "$organization_id" \
  '{name, slug, description, isActive, id: $id}' "$response_body")"
name="$(jq -r .name <<<"$organization")"

status="$(call "${kernel_url%/}/api/identity/organizations/${organization_id}")"
if [[ "$status" == "200" ]]; then
  echo "The kernel already has ${name} (${organization_id}): nothing to do."
  exit 0
fi
[[ "$status" == "404" ]] || { echo "The kernel at $kernel_url answered $status for organization $organization_id." >&2; exit 3; }

status="$(call -X POST "${kernel_url%/}/api/identity/organizations" -H 'Content-Type: application/json' -d "$organization")"
case "$status" in
  201) echo "Registered ${name} in the kernel as ${organization_id}." ;;
  *)   echo "The kernel refused ${name} (${organization_id}) with $status:" >&2; cat "$response_body" >&2; echo >&2; exit 3 ;;
esac
