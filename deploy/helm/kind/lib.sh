# shellcheck shell=bash
# XD01-557: what deploy/helm/kind/up.sh and scripts/release-local.sh share — sourced, never run. bash 3.2+, jq, curl.

# The images of a release, built from the repository root, and their Dockerfiles.
kind_image_names() { echo server gateway web neutral-operator fieldservice migrations; }
kind_dockerfile() {
  case "$1" in
    server) echo apps/GeoAssets.Server/Dockerfile ;;
    gateway) echo apps/GeoAssets.Gateway/Dockerfile ;;
    web) echo apps/GeoAssets.Web/Dockerfile ;;
    neutral-operator) echo apps/GeoAssets.NeutralOperator.Server/Dockerfile ;;
    fieldservice) echo apps/GeoAssets.FieldService.Server/Dockerfile ;;
    migrations) echo deploy/migrations/Dockerfile ;;
    *) return 1 ;;
  esac
}

# The digest (sha256:…) <registry>/<repository>:<tag> points at in a plain-HTTP registry (kind's), empty when absent.
kind_registry_digest() {
  local registry="$1" repository="$2" tag="$3"
  curl -fsS -o /dev/null -D - --max-time 20 \
    -H 'Accept: application/vnd.oci.image.index.v1+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.list.v2+json, application/vnd.docker.distribution.manifest.v2+json' \
    "http://$registry/v2/$repository/manifests/$tag" 2>/dev/null \
    | tr -d '\r' | awk 'tolower($1) == "docker-content-digest:" { print $2 }' || true
}

# The value of KEY in a KEY=VALUE env file (the last assignment wins; surrounding quotes dropped), empty when absent.
env_get() {
  local file="$1" key="$2" line value
  [[ -f "$file" ]] || return 0
  line="$(grep -E "^[[:space:]]*${key}=" "$file" | tail -n 1 || true)"
  value="${line#*=}"
  value="${value%$'\r'}"
  if [[ "$value" == \"*\" || "$value" == \'*\' ]]; then
    value="${value:1:${#value}-2}"
  fi
  printf '%s' "$value"
}

# A YAML scalar (a JSON string) for any value.
yaml_str() { jq -Rn --arg v "$1" '$v'; }

# kind_write_release_values <out dir> <env root> [silo names...]
# Writes <out dir>/<release>.yaml for kernel, each silo (default: coelba), gateway, web, neutral-operator, field-service.
kind_write_release_values() {
  local out="$1" env_root="$2"
  shift 2
  local silos=("$@")
  [[ ${#silos[@]} -gt 0 ]] || silos=(coelba)
  local server_env="$env_root/deploy/server/.env" web_env="$env_root/deploy/web/.env" no_env="$env_root/deploy/neutral-operator/.env"
  local ciam_instance ciam_tenant value pair i silo service_auth_enabled audiences=()
  mkdir -p "$out"

  ciam_instance="$(env_get "$server_env" AzureAdCiam__Instance)"
  ciam_tenant="$(env_get "$server_env" AzureAdCiam__TenantId)"
  for i in 0 1 2 3; do
    value="$(env_get "$server_env" "AzureAdCiam__AdditionalAudiences__$i")"
    [[ -z "$value" ]] || audiences+=("$value")
  done
  {
    echo "azureAdCiam:"
    [[ -z "$ciam_instance" ]] || echo "  instance: $(yaml_str "$ciam_instance")"
    [[ -z "$ciam_tenant" ]] || echo "  tenantId: $(yaml_str "$ciam_tenant")"
    value="$(env_get "$server_env" AzureAdCiam__ClientId)"
    [[ -z "$value" ]] || echo "  clientId: $(yaml_str "$value")"
    if [[ ${#audiences[@]} -eq 0 ]]; then
      echo "  additionalAudiences: []"
    else
      echo "  additionalAudiences:"
      for value in "${audiences[@]}"; do
        echo "    - $(yaml_str "$value")"
      done
    fi
  } > "$out/kernel.yaml"
  # Every silo is a kernel with the same API registration.
  for silo in "${silos[@]}"; do
    cp "$out/kernel.yaml" "$out/silo-$silo.yaml"
  done

  {
    echo "azureAdCiam:"
    [[ -z "$ciam_instance" ]] || echo "  instance: $(yaml_str "$ciam_instance")"
    [[ -z "$ciam_tenant" ]] || echo "  tenantId: $(yaml_str "$ciam_tenant")"
    echo "  metadataAddress: \"\""
  } > "$out/gateway.yaml"

  {
    echo "signIn:"
    for pair in authority:GEOASSETS_CIAM_AUTHORITY clientId:GEOASSETS_CIAM_CLIENT_ID apiScope:GEOASSETS_API_SCOPE \
                ipBillingApiScope:GEOASSETS_IPBILLING_API_SCOPE neutralOperatorApiScope:GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE; do
      echo "  ${pair%%:*}: $(yaml_str "$(env_get "$web_env" "${pair#*:}")")"
    done
  } > "$out/web.yaml"

  service_auth_enabled=false
  [[ "$(env_get "$no_env" SERVICE_AUTH_ENABLED)" != "true" ]] || service_auth_enabled=true
  {
    echo "azureAdCiam:"
    for pair in instance:AzureAdCiam__Instance tenantId:AzureAdCiam__TenantId clientId:AzureAdCiam__ClientId; do
      value="$(env_get "$no_env" "${pair#*:}")"
      [[ -z "$value" ]] || echo "  ${pair%%:*}: $(yaml_str "$value")"
    done
    echo "serviceAuth:"
    echo "  enabled: $service_auth_enabled"
    if [[ "$service_auth_enabled" == true ]]; then
      for pair in instance:SERVICE_AUTH_INSTANCE tenantId:SERVICE_AUTH_TENANT_ID clientId:SERVICE_AUTH_CLIENT_ID scope:SERVICE_AUTH_SCOPE; do
        echo "  ${pair%%:*}: $(yaml_str "$(env_get "$no_env" "${pair#*:}")")"
      done
    fi
  } > "$out/neutral-operator.yaml"

  {
    echo "azureAdCiam:"
    [[ -z "$ciam_instance" ]] || echo "  instance: $(yaml_str "$ciam_instance")"
    [[ -z "$ciam_tenant" ]] || echo "  tenantId: $(yaml_str "$ciam_tenant")"
    value="$(env_get "$server_env" AzureAdCiam__ClientId)"
    [[ -z "$value" ]] || echo "  clientId: $(yaml_str "$value")"
    echo "serviceAuth:"
    echo "  enabled: $service_auth_enabled"
    if [[ "$service_auth_enabled" == true ]]; then
      for pair in instance:SERVICE_AUTH_INSTANCE tenantId:SERVICE_AUTH_TENANT_ID clientId:SERVICE_AUTH_CLIENT_ID scope:SERVICE_AUTH_SCOPE; do
        echo "  ${pair%%:*}: $(yaml_str "$(env_get "$no_env" "${pair#*:}")")"
      done
    fi
  } > "$out/field-service.yaml"
}
