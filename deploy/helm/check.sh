#!/usr/bin/env bash
# XD01-553: the static checks of the GeoAssets Helm charts — `helm lint --strict` and `helm template` piped through
# `kubeconform -strict` for every chart, with its defaults and with every values file it is deployed with (the COELBA silo,
# the kind overlays, and — XD01-557 — the staging and production environments, rendered by release.sh). Nothing touches
# a cluster.
#
#   deploy/helm/check.sh [--kubernetes-version <x.y.z>]
#
# Requires helm and kubeconform (kubeconform downloads the Kubernetes JSON schemas on first use). Exit 0 = every check
# passed; 1 = a check failed; 3 = a tool is missing.
set -euo pipefail

helm_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
kubernetes_version=1.37.0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --kubernetes-version) [[ $# -ge 2 ]] || { echo "check: --kubernetes-version needs a value" >&2; exit 2; }; kubernetes_version="$2"; shift 2 ;;
    -h|--help) sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "check: unknown option '$1'" >&2; exit 2 ;;
  esac
done

for tool in helm kubeconform dotnet; do
  command -v "$tool" >/dev/null 2>&1 || { echo "check: $tool is not on the PATH" >&2; exit 3; }
done

# Export strongly-typed C# Helm values from Pulumi (GeoAssets.Deploy.Workloads) for kind, staging, and production.
placeholders="$(mktemp -d "${TMPDIR:-/tmp}/geoassets-check.XXXXXX")"
trap 'rm -rf "$placeholders"' EXIT
workloads_proj="$helm_dir/../pulumi/src/GeoAssets.Deploy.Workloads/GeoAssets.Deploy.Workloads.csproj"
dotnet build "$workloads_proj" --no-restore --configuration Release --verbosity quiet >/dev/null 2>&1 \
  || dotnet build "$workloads_proj" --configuration Release --verbosity quiet >/dev/null
for env_name in kind staging production; do
  dotnet run --no-build --configuration Release --project "$workloads_proj" -- \
    --export-values "$env_name" "$placeholders/exported/$env_name"
done

# The values every chart requires (image, Secret name, URLs) — placeholders that only make the templates render.
common=(--set image.repository=registry.invalid/geoassets --set image.tag=check)
# The migration image of the charts with migration Jobs (XD01-554: kernel, neutral-operator; XD01-616: fieldservice).
migrations=(--set migrations.image.repository=registry.invalid/geoassets-migrations)
failed=0

run() {
  local label="$1" chart="$2"
  shift 2
  printf '== %s\n' "$label"
  if ! helm lint --strict "$helm_dir/$chart" "${common[@]}" "$@" >/dev/null; then
    helm lint --strict "$helm_dir/$chart" "${common[@]}" "$@" || true
    echo "FAIL: helm lint ($label)" >&2
    failed=1
    return
  fi
  if ! helm template "check-${chart#geoassets-}" "$helm_dir/$chart" --namespace geoassets "${common[@]}" "$@" \
      | kubeconform -strict -summary -kubernetes-version "$kubernetes_version" -; then
    echo "FAIL: kubeconform ($label)" >&2
    failed=1
  fi
}

kind="$placeholders/exported/kind"
run "kernel (defaults)" geoassets-kernel --set secret.name=kernel-secrets "${migrations[@]}"
run "kernel (no migration Jobs)" geoassets-kernel --set secret.name=kernel-secrets --set migrations.enabled=false
run "kernel (migrations: own Secret key, digest, rewrites allowed, own service account)" geoassets-kernel \
  --set secret.name=kernel-secrets "${migrations[@]}" --set migrations.secretKey=migrationConnectionString \
  --set migrations.image.digest=sha256:0000000000000000000000000000000000000000000000000000000000000000 \
  --set 'migrations.allowTableRewrites={20261126221155_AddGeoEntityGeom3857}' --set migrations.serviceAccount.create=false \
  --set migrations.serviceAccount.name=kernel
run "kernel (shared kernel, kind)" geoassets-kernel -f "$kind/kernel.yaml"
# A production-shaped silo: an organization id and the database peer of its egress policy are per environment.
silo_env=(--set silo.organizationId=00000000-0000-4000-8000-000000000000
  --set-json 'networkPolicy.egress.database.to=[{"ipBlock":{"cidr":"10.40.4.4/32"}}]')
run "kernel (silo COELBA)" geoassets-kernel -f "$helm_dir/geoassets-kernel/values-silo-coelba.yaml" "${silo_env[@]}" "${migrations[@]}"
run "kernel (silo COELBA, kind)" geoassets-kernel -f "$helm_dir/geoassets-kernel/values-silo-coelba.yaml" -f "$kind/silo-coelba.yaml"
run "kernel (Kafka, Secrets Store CSI)" geoassets-kernel --set secret.name=kernel-secrets "${migrations[@]}" --set broker.transport=Kafka \
  --set broker.kafka.bootstrapServers=kafka:9092 --set secretsStoreCsi.enabled=true --set secretsStoreCsi.secretProviderClass=geoassets-kernel
run "gateway (defaults)" geoassets-gateway
run "gateway (kind)" geoassets-gateway -f "$kind/gateway.yaml"
run "web (defaults)" geoassets-web --set gatewayUrl=https://api.example.invalid
run "web (kind)" geoassets-web -f "$kind/web.yaml"
run "neutral-operator (defaults)" geoassets-neutral-operator --set secret.name=neutral-operator-secrets --set kernelBaseUrl=http://kernel:8080 \
  "${migrations[@]}"
run "neutral-operator (kind)" geoassets-neutral-operator -f "$kind/neutral-operator.yaml" --set serviceAuth.enabled=true \
  --set serviceAuth.tenantId=check --set serviceAuth.clientId=check --set serviceAuth.scope=check
run "fieldservice (defaults)" geoassets-fieldservice --set secret.name=field-service-secrets --set kernelBaseUrl=http://kernel:8080 \
  "${migrations[@]}"
run "fieldservice (kind)" geoassets-fieldservice -f "$kind/field-service.yaml" --set serviceAuth.enabled=true \
  --set serviceAuth.tenantId=check --set serviceAuth.clientId=check --set serviceAuth.scope=check
run "fieldservice (Tier-2 dedicated silo, no migration Jobs)" geoassets-fieldservice \
  -f "$helm_dir/geoassets-fieldservice/values-dedicated-silo.yaml" --set multiTenancy.tenantName=check \
  --set kernelBaseUrl=http://kernel:8080 --set migrations.enabled=false --set networkPolicy.enabled=false

# The release workflow's environments (staging and production), exported from Pulumi C# HelmValuesBuilders,
# with placeholders for non-committed runtime overlays (organizationId, silo DB egress peer, Web gatewayUrl).
mkdir -p "$placeholders/values" "$placeholders/digests"
cat > "$placeholders/values/silo-coelba.yaml" <<'YAML'
silo:
  organizationId: 00000000-0000-4000-8000-000000000000
networkPolicy:
  egress:
    database:
      to:
        - ipBlock:
            cidr: 10.40.4.4/32
YAML
printf 'gatewayUrl: https://api.example.invalid\n' > "$placeholders/values/web.yaml"
for name in server gateway web neutral-operator fieldservice migrations; do
  printf 'sha256:%064d\n' 0 > "$placeholders/digests/$name"
done
for environment in staging production; do
  printf '== environment %s (Pulumi C# values | helm template | kubeconform)\n' "$environment"
  env_dir="$placeholders/exported/$environment"
  {
    for release in kernel silo-coelba gateway web neutral-operator field-service; do
      [[ -f "$env_dir/$release.yaml" ]] || continue
      case "$release" in
        kernel|silo-*) chart=geoassets-kernel; image=server; has_mig=true ;;
        neutral-operator) chart=geoassets-neutral-operator; image=neutral-operator; has_mig=true ;;
        field-service) chart=geoassets-fieldservice; image=fieldservice; has_mig=true ;;
        *) chart="geoassets-$release"; image="$release"; has_mig=false ;;
      esac
      vals=()
      [[ "$release" != silo-* ]] || vals+=(-f "$helm_dir/geoassets-kernel/values-$release.yaml")
      vals+=(-f "$env_dir/$release.yaml")
      [[ ! -f "$placeholders/values/$release.yaml" ]] || vals+=(-f "$placeholders/values/$release.yaml")
      sets=(--set-string "image.repository=registry.invalid/geoassets/$image" --set-string "image.tag=check" --set-string "image.digest=$(cat "$placeholders/digests/$image")")
      if [[ "$has_mig" == true ]]; then
        sets+=(--set-string "migrations.image.repository=registry.invalid/geoassets/migrations" --set-string "migrations.image.tag=check" --set-string "migrations.image.digest=$(cat "$placeholders/digests/migrations")")
      fi
      helm template "$release" "$helm_dir/$chart" -n geoassets "${vals[@]}" "${sets[@]}"
    done
  } | kubeconform -strict -summary -kubernetes-version "$kubernetes_version" - || {
    echo "FAIL: helm template | kubeconform (environment $environment)" >&2
    failed=1
  }
done

# Values the charts must refuse (the render fails with the message given).
refuse() {
  local label="$1" expected="$2" chart="$3" output
  shift 3
  printf '== refused: %s\n' "$label"
  if output="$(helm template "check-${chart#geoassets-}" "$helm_dir/$chart" "${common[@]}" "$@" 2>&1)"; then
    echo "FAIL: rendered, expected a refusal ($label)" >&2
    failed=1
  elif ! grep -q "$expected" <<< "$output"; then
    printf 'FAIL: refused for another reason (%s):\n%s\n' "$label" "$output" >&2
    failed=1
  fi
}
refuse "silo without an organization id" "silo.organizationId is required" geoassets-kernel "${migrations[@]}" \
  -f "$helm_dir/geoassets-kernel/values-silo-coelba.yaml" --set-json 'networkPolicy.egress.database.to=[{"ipBlock":{"cidr":"10.40.4.4/32"}}]'
refuse "silo egress without a database peer" "egress.database.to is required" geoassets-kernel "${migrations[@]}" \
  -f "$helm_dir/geoassets-kernel/values-silo-coelba.yaml" --set silo.organizationId=00000000-0000-4000-8000-000000000000
refuse "kernel NetworkPolicy without peers" "networkPolicy.from is empty" geoassets-kernel --set secret.name=s "${migrations[@]}" \
  --set-json 'networkPolicy.from=[]'
refuse "neutral-operator NetworkPolicy without peers" "networkPolicy.from is empty" geoassets-neutral-operator \
  --set secret.name=s --set kernelBaseUrl=http://kernel:8080 "${migrations[@]}" --set-json 'networkPolicy.from=[]'
refuse "fieldservice NetworkPolicy without peers" "networkPolicy.from is empty" geoassets-fieldservice \
  --set secret.name=s --set kernelBaseUrl=http://kernel:8080 "${migrations[@]}" --set-json 'networkPolicy.from=[]'
refuse "fieldservice without the kernel's URL" "kernelBaseUrl is required" geoassets-fieldservice --set secret.name=s \
  "${migrations[@]}"
refuse "fieldservice without a Secret" "secret.name is required" geoassets-fieldservice --set kernelBaseUrl=http://kernel:8080 \
  "${migrations[@]}"
refuse "fieldservice dedicated silo without a tenant name" "multiTenancy.tenantName is required" geoassets-fieldservice \
  --set secret.name=s --set kernelBaseUrl=http://kernel:8080 "${migrations[@]}" --set multiTenancy.mode=DedicatedSingleTenant
refuse "fieldservice migration Jobs without their image" "migrations.image.repository is required" geoassets-fieldservice \
  --set secret.name=s --set kernelBaseUrl=http://kernel:8080
refuse "kernel migration Jobs without their image" "migrations.image.repository is required" geoassets-kernel \
  --set secret.name=s
refuse "neutral-operator migration Jobs without their image" "migrations.image.repository is required" \
  geoassets-neutral-operator --set secret.name=s --set kernelBaseUrl=http://kernel:8080
refuse "kernel migration Jobs without a chain" "migrations.chains is empty" geoassets-kernel --set secret.name=s \
  "${migrations[@]}" --set-json 'migrations.chains=[]'
refuse "a table-rewrite allowance that is no migration id" "allowTableRewrites" geoassets-kernel --set secret.name=s \
  "${migrations[@]}" --set 'migrations.allowTableRewrites={geo_entity}'

if [[ "$failed" -ne 0 ]]; then
  echo "check: FAILED" >&2
  exit 1
fi
echo "check: every chart passed helm lint --strict and kubeconform -strict (Kubernetes $kubernetes_version)"
