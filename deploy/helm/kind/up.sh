#!/usr/bin/env bash
# XD01-553: the local kind test of the GeoAssets Helm charts, reproducible end to end — creates (or reuses) the kind
# cluster "geoassets" and its local image registry, builds and pushes the images, deploys Postgres and the Service Bus
# emulator inside the cluster, creates the Secrets, installs the five releases (kernel, silo-coelba, gateway, web,
# neutral-operator) — whose pre-install/pre-upgrade Jobs migrate their databases (XD01-554) — seeds a small sample dataset
# and checks them. Re-running it upgrades in place.
#
#   deploy/helm/kind/up.sh [--no-build] [--tag <tag>] [--env-root <dir>] [--with-gdal] [--skip-checks]
#
# Options:
#   --no-build       push nothing: use the images already in the local registry under --tag
#   --tag <tag>      the image tag (default: the checkout's short commit, plus -dirty when it has uncommitted changes)
#   --env-root <dir> the checkout whose git-ignored env files hold the CIAM settings and the service-caller credentials
#                    (default: this checkout): deploy/server/.env, deploy/web/.env, deploy/neutral-operator/.env
#   --with-gdal      build the kernel image with the GDAL plugin (INCLUDE_GDAL_PLUGIN=true, about +150 MB); default off
#   --skip-checks    skip deploy/helm/check.sh (helm lint + kubeconform) before installing
#
# Everything secret is generated here (Postgres and SQL Server passwords, `openssl rand`) or read from those env files at
# run time, and only ever written to Kubernetes Secrets — never to a file of the repository. Without the env files the
# hosts start with appsettings.json's CIAM placeholders (every authenticated call 401) and NeutralOperator.Server never
# becomes Ready (its /readyz needs the service-caller credentials).
#
# Requires docker, kind, kubectl, helm, openssl, curl and jq (bash 3.2+). Ports: 127.0.0.1:8081 (the ingress) and
# 127.0.0.1:5001 (the registry) must be free. Tear down with deploy/helm/kind/down.sh.
#
# Exit codes: 0 ready and checked; 2 usage; 3 a prerequisite is missing; 4 an image build failed; 5 a dependency or a
# release did not become ready; 6 a post-install check failed.
set -euo pipefail

kind_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
helm_dir="$(cd "$kind_dir/.." && pwd)"
repo_root="$(cd "$helm_dir/../.." && pwd)"

cluster=geoassets
context="kind-$cluster"
registry_name=geoassets-kind-registry
registry_port=5001
registry_image=registry:3@sha256:29172d09b5bc18e830ee72cb587f969766f6305b479daacab52575e1bbc27469
registry="localhost:$registry_port"
traefik_chart_version=43.0.1
postgis_image=postgis/postgis:16-3.5@sha256:94146ac37bc61e2322f88016056c5920729cb8c64c8542ed590af8fc2abdac07
mssql_image=mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04@sha256:c1aa8afe9b06eab64c9774a4802dcd032205d1be785b1fd51e1c0151e7586b74
apps_ns=geoassets
deps_ns=geoassets-deps
ingress_ns=traefik

build=true
tag=""
env_root="$repo_root"
include_gdal=false
checks=true

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-build) build=false; shift ;;
    --tag) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; tag="$2"; shift 2 ;;
    --env-root) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; env_root="$(cd "$2" && pwd)"; shift 2 ;;
    --with-gdal) include_gdal=true; shift ;;
    --skip-checks) checks=false; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "up: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done

log() { printf '\n\033[1;36m[kind]\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m[kind] warning:\033[0m %s\n' "$*" >&2; }
die() { local code="$1"; shift; printf '\033[1;31m[kind] error:\033[0m %s\n' "$*" >&2; exit "$code"; }

for tool in docker kind kubectl helm openssl curl jq; do
  command -v "$tool" >/dev/null 2>&1 || die 3 "$tool is not on the PATH"
done
docker info >/dev/null 2>&1 || die 3 "docker is not reachable"

if [[ -z "$tag" ]]; then
  tag="$(git -C "$repo_root" rev-parse --short=12 HEAD)"
  if [[ -n "$(git -C "$repo_root" status --porcelain)" ]]; then
    tag="$tag-dirty"
  fi
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/geoassets-kind.XXXXXX")"
chmod 700 "$work"
trap 'rm -rf "$work"' EXIT

k() { kubectl --context "$context" "$@"; }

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

# A key of an existing Secret, decoded — empty when the Secret or the key is absent.
secret_value() {
  k get secret "$2" -n "$1" -o "jsonpath={.data.$3}" 2>/dev/null | base64 --decode 2>/dev/null || true
}

# Creates or updates a generic Secret from files of $work/secrets/<name>/<key> (values never appear on a command line).
apply_secret() {
  local namespace="$1" name="$2" dir="$work/secrets/$2" args=() file
  for file in "$dir"/*; do
    args+=(--from-file="$(basename "$file")=$file")
  done
  # Server-side apply: no kubectl.kubernetes.io/last-applied-configuration annotation, which would hold a second copy of
  # the Secret's data (dropped from a Secret an earlier client-side apply annotated).
  k create secret generic "$name" -n "$namespace" "${args[@]}" --dry-run=client -o yaml \
    | k apply --server-side --force-conflicts --field-manager=geoassets-kind-up -f - >/dev/null
  k annotate secret "$name" -n "$namespace" kubectl.kubernetes.io/last-applied-configuration- >/dev/null 2>&1 || true
}

put_secret_key() {
  local name="$1" key="$2" value="$3"
  mkdir -p "$work/secrets/$name"
  printf '%s' "$value" > "$work/secrets/$name/$key"
}

if [[ "$checks" == true ]]; then
  log "Static checks (helm lint + kubeconform)"
  "$helm_dir/check.sh"
fi

# ── 1. Local registry ──────────────────────────────────────────────────────────────────────────────────────────────
log "Local registry $registry_name on 127.0.0.1:$registry_port"
if [[ "$(docker inspect -f '{{.State.Running}}' "$registry_name" 2>/dev/null || true)" != "true" ]]; then
  if docker inspect "$registry_name" >/dev/null 2>&1; then
    docker start "$registry_name" >/dev/null
  else
    docker run -d --restart=unless-stopped --name "$registry_name" -p "127.0.0.1:$registry_port:5000" "$registry_image" >/dev/null
  fi
fi

# ── 2. Cluster ─────────────────────────────────────────────────────────────────────────────────────────────────────
if grep -qx "$cluster" <<< "$(kind get clusters 2>/dev/null)"; then
  log "kind cluster $cluster exists: reusing it"
else
  log "Creating kind cluster $cluster (kind-config.yaml)"
  kind create cluster --config "$kind_dir/kind-config.yaml" --wait 120s
fi
if [[ "$(docker inspect -f '{{json .NetworkSettings.Networks.kind}}' "$registry_name")" == "null" ]]; then
  docker network connect kind "$registry_name"
fi
for node in $(kind get nodes --name "$cluster"); do
  docker exec "$node" mkdir -p "/etc/containerd/certs.d/$registry"
  printf '[host."http://%s:5000"]\n' "$registry_name" | docker exec -i "$node" cp /dev/stdin "/etc/containerd/certs.d/$registry/hosts.toml"
done
k apply -f - >/dev/null <<EOF
apiVersion: v1
kind: ConfigMap
metadata:
  name: local-registry-hosting
  namespace: kube-public
data:
  localRegistryHosting.v1: |
    host: "$registry"
    help: "https://kind.sigs.k8s.io/docs/user/local-registry/"
EOF
# The node pools' labels and taint (kind-config.yaml, as deploy/terraform/azure's AKS pools), also set on the running
# nodes so a cluster created by an earlier kind-config.yaml is brought in line without being recreated — dropping the
# earlier generic silo taint (geoassets.io/pool=silo), which a second company's silo would have shared with COELBA's.
k label node "$cluster-worker" geoassets.io/tier=shared --overwrite >/dev/null
k label node "$cluster-worker2" geoassets.io/silo=coelba --overwrite >/dev/null
k taint node "$cluster-worker2" geoassets.io/silo=coelba:NoSchedule --overwrite >/dev/null
if grep -qw 'geoassets.io/pool' <<< "$(k get node "$cluster-worker2" -o jsonpath='{.spec.taints[*].key}')"; then
  k taint node "$cluster-worker2" geoassets.io/pool- >/dev/null
fi
shared_node="$(k get nodes -l geoassets.io/tier=shared -o jsonpath='{.items[0].metadata.name}')"
[[ -n "$shared_node" ]] || die 5 "no node labelled geoassets.io/tier=shared"

# ── 3. Images ──────────────────────────────────────────────────────────────────────────────────────────────────────
images=(server gateway web neutral-operator migrations)
if [[ "$build" == true ]]; then
  log "Building and pushing the images ($registry/geoassets/*:$tag)"
  build_image() {
    local name="$1" dockerfile="$2"
    shift 2
    echo "-- $name ($dockerfile)"
    docker build -f "$repo_root/$dockerfile" -t "$registry/geoassets/$name:$tag" "$@" "$repo_root" || die 4 "building $name failed"
    docker push --quiet "$registry/geoassets/$name:$tag" >/dev/null || die 4 "pushing $name failed"
  }
  build_image server apps/GeoAssets.Server/Dockerfile --build-arg "INCLUDE_GDAL_PLUGIN=$include_gdal"
  build_image gateway apps/GeoAssets.Gateway/Dockerfile
  build_image web apps/GeoAssets.Web/Dockerfile
  build_image neutral-operator apps/GeoAssets.NeutralOperator.Server/Dockerfile
  build_image migrations deploy/migrations/Dockerfile
else
  for name in "${images[@]}"; do
    curl -fsS -o /dev/null -H 'Accept: application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json, application/vnd.oci.image.index.v1+json' \
      "http://$registry/v2/geoassets/$name/manifests/$tag" || die 3 "--no-build: $registry/geoassets/$name:$tag is not in the registry"
  done
fi

# Postgres+PostGIS and SQL Server publish linux/amd64 only: pulled for that platform and loaded into the shared node
# (emulated on Apple Silicon, as in Docker Desktop).
log "Loading the amd64-only dependency images into $shared_node"
load_amd64() {
  local source="$1" local_name="$2"
  if ! docker image inspect "$local_name" >/dev/null 2>&1; then
    docker pull --quiet --platform linux/amd64 "$source" >/dev/null
    docker tag "$source" "$local_name"
  fi
  kind load docker-image "$local_name" --name "$cluster" --nodes "$shared_node"
}
load_amd64 "$postgis_image" geoassets-kind/postgis:16-3.5
load_amd64 "$mssql_image" geoassets-kind/mssql:2022-CU14

# ── 4. Namespaces, ingress controller ─────────────────────────────────────────────────────────────────────────────
log "Namespaces ($apps_ns enforces Pod Security 'restricted')"
k create namespace "$deps_ns" --dry-run=client -o yaml | k apply -f - >/dev/null
k create namespace "$apps_ns" --dry-run=client -o yaml | k apply -f - >/dev/null
k label namespace "$apps_ns" --overwrite \
  pod-security.kubernetes.io/enforce=restricted pod-security.kubernetes.io/enforce-version=latest \
  pod-security.kubernetes.io/warn=restricted pod-security.kubernetes.io/audit=restricted >/dev/null

log "Ingress controller (Traefik chart $traefik_chart_version, NodePort 30080 -> 127.0.0.1:8081)"
helm --kube-context "$context" upgrade --install traefik traefik --repo https://traefik.github.io/charts \
  --version "$traefik_chart_version" -n "$ingress_ns" --create-namespace --skip-crds \
  -f "$kind_dir/traefik-values.yaml" --wait --timeout 5m >/dev/null

# ── 5. Postgres and the Service Bus emulator ──────────────────────────────────────────────────────────────────────
log "Dependencies in $deps_ns: Postgres + PostGIS, the Service Bus emulator"
postgres_password="$(secret_value "$deps_ns" postgres password)"
[[ -n "$postgres_password" ]] || postgres_password="$(openssl rand -hex 24)"
sa_password="$(secret_value "$deps_ns" servicebus saPassword)"
[[ -n "$sa_password" ]] || sa_password="Sb1-$(openssl rand -hex 16)"
put_secret_key postgres password "$postgres_password"
put_secret_key servicebus saPassword "$sa_password"
apply_secret "$deps_ns" postgres
apply_secret "$deps_ns" servicebus
k create configmap servicebus-config -n "$deps_ns" --from-file=Config.json="$repo_root/deploy/broker/Config.json" \
  --dry-run=client -o yaml | k apply -f - >/dev/null
k apply -f "$kind_dir/deps/postgres.yaml" -f "$kind_dir/deps/servicebus.yaml" >/dev/null
k rollout status deployment/postgres -n "$deps_ns" --timeout 5m || die 5 "Postgres did not become ready"

# ── 6. Databases ───────────────────────────────────────────────────────────────────────────────────────────────────
# Migrated by the releases' own pre-install/pre-upgrade Jobs (XD01-554, step 8), seeded after them. XD01-553's stopgap
# bootstrap Job and its ConfigMap go away from a cluster that still has them.
k delete job db-bootstrap -n "$deps_ns" --ignore-not-found >/dev/null
k delete configmap db-bootstrap -n "$deps_ns" --ignore-not-found >/dev/null

k rollout status deployment/servicebus-sql -n "$deps_ns" --timeout 10m || die 5 "SQL Server did not become ready"
k rollout status deployment/servicebus-emulator -n "$deps_ns" --timeout 10m || die 5 "the Service Bus emulator did not become ready"

# ── 7. Secrets and CIAM settings of the releases ───────────────────────────────────────────────────────────────────
log "Secrets of the releases (generated, or read from $env_root/deploy/*/.env)"
server_env="$env_root/deploy/server/.env"
web_env="$env_root/deploy/web/.env"
no_env="$env_root/deploy/neutral-operator/.env"
for file in "$server_env" "$web_env" "$no_env"; do
  [[ -f "$file" ]] || warn "$file not found: its CIAM settings stay appsettings.json's placeholders"
done

pg_host="postgres.$deps_ns.svc.cluster.local"
connection() { printf 'Host=%s;Port=5432;Database=%s;Username=postgres;Password=%s' "$pg_host" "$1" "$postgres_password"; }
# The emulator's fixed, documented development key (deploy/broker/README.md) — not a secret, but a connection string,
# so it goes to the Secrets like a real namespace's would.
servicebus_connection="Endpoint=sb://servicebus-emulator.$deps_ns.svc.cluster.local;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"

put_secret_key kernel-secrets connectionString "$(connection geoassets)"
put_secret_key kernel-secrets serviceBusConnectionString "$servicebus_connection"
put_secret_key silo-coelba-secrets connectionString "$(connection geoassets_coelba)"
put_secret_key silo-coelba-secrets serviceBusConnectionString "$servicebus_connection"
put_secret_key neutral-operator-secrets connectionString "$(connection geoassets_neutral_operator)"
put_secret_key neutral-operator-secrets serviceBusConnectionString "$servicebus_connection"
service_auth_enabled="$(env_get "$no_env" SERVICE_AUTH_ENABLED)"
if [[ "$service_auth_enabled" == "true" ]]; then
  put_secret_key neutral-operator-secrets serviceAuthClientSecret "$(env_get "$no_env" SERVICE_AUTH_CLIENT_SECRET)"
else
  service_auth_enabled=false
  warn "SERVICE_AUTH_ENABLED is not true in $no_env: NeutralOperator.Server will not become Ready"
fi
for name in kernel-secrets silo-coelba-secrets neutral-operator-secrets; do
  apply_secret "$apps_ns" "$name"
done

# Generated values (CIAM ids are not secrets, but the repository is public): kept in $work, removed on exit.
ciam_instance="$(env_get "$server_env" AzureAdCiam__Instance)"
ciam_tenant="$(env_get "$server_env" AzureAdCiam__TenantId)"
kernel_values="$work/kernel-ciam.yaml"
audiences=()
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
} > "$kernel_values"

gateway_values="$work/gateway-ciam.yaml"
{
  echo "azureAdCiam:"
  [[ -z "$ciam_instance" ]] || echo "  instance: $(yaml_str "$ciam_instance")"
  [[ -z "$ciam_tenant" ]] || echo "  tenantId: $(yaml_str "$ciam_tenant")"
  echo "  metadataAddress: \"\""
} > "$gateway_values"

web_values="$work/web-signin.yaml"
{
  echo "signIn:"
  for pair in authority:GEOASSETS_CIAM_AUTHORITY clientId:GEOASSETS_CIAM_CLIENT_ID apiScope:GEOASSETS_API_SCOPE \
              ipBillingApiScope:GEOASSETS_IPBILLING_API_SCOPE neutralOperatorApiScope:GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE; do
    echo "  ${pair%%:*}: $(yaml_str "$(env_get "$web_env" "${pair#*:}")")"
  done
} > "$web_values"

no_values="$work/neutral-operator-ciam.yaml"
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
} > "$no_values"

# ── 8. Releases ────────────────────────────────────────────────────────────────────────────────────────────────────
install() {
  local release="$1" chart="$2"
  shift 2
  log "helm upgrade --install $release ($chart)"
  if ! helm --kube-context "$context" upgrade --install "$release" "$helm_dir/$chart" -n "$apps_ns" \
      --set "image.tag=$tag" --set image.pullPolicy=Always "$@" --wait --timeout 10m; then
    k get pods -n "$apps_ns" -o wide >&2 || true
    die 5 "release $release did not become ready"
  fi
}
install kernel geoassets-kernel -f "$kind_dir/values/kernel.yaml" -f "$kernel_values"
install silo-coelba geoassets-kernel -f "$helm_dir/geoassets-kernel/values-silo-coelba.yaml" \
  -f "$kind_dir/values/silo-coelba.yaml" -f "$kernel_values"

# The sample dataset (deploy/test/db/seed, re-runnable: ON CONFLICT DO NOTHING) into the databases the kernel's and the
# silo's Jobs just migrated: a few poles, the COELBA organization, test memberships — never COELBA's network. The hosts
# cache their catalogs at start, so when the seed added features they restart to read them (once per fresh database).
log "Sample data (deploy/test/db/seed) into geoassets and geoassets_coelba"
psql_on() { k exec -i -n "$deps_ns" deploy/postgres -- psql -U postgres -X -q -v ON_ERROR_STOP=1 -d "$1" "${@:2}"; }
seeded_features() {
  psql_on geoassets -tAc "SELECT count(*) FROM geo_entity WHERE \"Id\" LIKE 'e2e-%'"
  psql_on geoassets_coelba -tAc "SELECT count(*) FROM geo_entity WHERE \"Id\" LIKE 'e2e-%'"
}
before="$(seeded_features)" || die 5 "reading the sample data failed"
psql_on geoassets < "$repo_root/deploy/test/db/seed/kernel.sql" >/dev/null || die 5 "seeding geoassets failed"
psql_on geoassets_coelba < "$repo_root/deploy/test/db/seed/silo-coelba.sql" >/dev/null || die 5 "seeding geoassets_coelba failed"
if [[ "$(seeded_features)" != "$before" ]]; then
  log "New sample features: restarting kernel and silo-coelba so their catalogs read them"
  k rollout restart deployment/kernel deployment/silo-coelba -n "$apps_ns" >/dev/null
  k rollout status deployment/kernel -n "$apps_ns" --timeout 10m || die 5 "kernel did not become ready after the seed"
  k rollout status deployment/silo-coelba -n "$apps_ns" --timeout 10m || die 5 "silo-coelba did not become ready after the seed"
fi

install gateway geoassets-gateway -f "$kind_dir/values/gateway.yaml" -f "$gateway_values"
install web geoassets-web -f "$kind_dir/values/web.yaml" -f "$web_values"
install neutral-operator geoassets-neutral-operator -f "$kind_dir/values/neutral-operator.yaml" -f "$no_values"

# ── 9. Checks ──────────────────────────────────────────────────────────────────────────────────────────────────────
log "Checks"
failures=0
expect() {
  local description="$1" expected="$2" url="$3" status
  shift 3
  status="$(curl -s -o /dev/null -w '%{http_code}' --max-time 20 --resolve api.localhost:8081:127.0.0.1 "$@" "$url" || true)"
  if [[ "$status" == "$expected" ]]; then
    printf '  ok   %-58s %s\n' "$description" "$status"
  else
    printf '  FAIL %-58s %s (expected %s)\n' "$description" "$status" "$expected" >&2
    failures=$((failures + 1))
  fi
}
expect "web: GET http://localhost:8081/" 200 http://localhost:8081/
expect "web: appsettings.Production.json" 200 http://localhost:8081/appsettings.Production.json
expect "gateway: GET /healthz" 200 http://api.localhost:8081/healthz
expect "kernel via gateway: GET /tiles/style.json without a token" 401 http://api.localhost:8081/tiles/style.json
expect "silo via gateway: GET /silos/coelba.local/tiles/style.json" 401 http://api.localhost:8081/silos/coelba.local/tiles/style.json
expect "gateway: an unknown silo's /silos/… path" 404 http://api.localhost:8081/silos/unknown.local/tiles/style.json
expect "gateway: no example silo (acme.example.com) configured" 404 http://api.localhost:8081/silos/acme.example.com/tiles/style.json
expect "silo via gateway: X-Tenant-Domain coelba.local, /tiles/style.json" 401 http://api.localhost:8081/tiles/style.json -H 'X-Tenant-Domain: coelba.local'
expect "gateway: CORS preflight from http://localhost:8081" 204 http://api.localhost:8081/api/geoassets/features \
  -X OPTIONS -H 'Origin: http://localhost:8081' -H 'Access-Control-Request-Method: GET'

silo_node="$(k get nodes -l geoassets.io/silo=coelba -o jsonpath='{.items[0].metadata.name}')"
misplaced="$(k get pods -n "$apps_ns" -o json | jq -r --arg silo "$silo_node" '.items[]
  | select((.metadata.labels["geoassets.io/tenant-domain"] != null) != (.spec.nodeName == $silo))
  | .metadata.name')"
if [[ -z "$misplaced" ]]; then
  printf '  ok   %-58s %s\n' "silo pods on the silo node only ($silo_node)" "placement"
else
  printf '  FAIL pods on the wrong node pool: %s\n' "$misplaced" >&2
  failures=$((failures + 1))
fi
# Completed migration Jobs' pods (phase Succeeded) are never Ready, and need not be.
not_ready="$(k get pods -n "$apps_ns" -o json | jq -r '.items[] | select(.status.phase != "Succeeded")
  | select(([.status.conditions[]? | select(.type == "Ready" and .status == "True")] | length) == 0) | .metadata.name')"
if [[ -z "$not_ready" ]]; then
  printf '  ok   %-58s %s\n' "every pod in $apps_ns Ready" "ready"
else
  printf '  FAIL pods not Ready: %s\n' "$not_ready" >&2
  failures=$((failures + 1))
fi

k get pods -A -o wide
if [[ "$failures" -ne 0 ]]; then
  die 6 "$failures check(s) failed"
fi

cat <<EOF

[kind] Ready. The Web app: http://localhost:8081 (sign in there — never 127.0.0.1); the gateway: http://api.localhost:8081.
       Image tag $tag. Tear down: deploy/helm/kind/down.sh
EOF
