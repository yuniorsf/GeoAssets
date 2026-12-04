#!/usr/bin/env bash
# XD01-555: installs (or upgrades) the self-hosted observability stack in a Kubernetes namespace of its own — the
# OpenTelemetry Collector, Prometheus with Alertmanager, Loki, Tempo and Grafana — from the upstream charts at pinned
# versions with deploy/otel/kubernetes/values, and the configuration files the Compose stack uses (deploy/otel/collector,
# alerts, alertmanager, loki, tempo, grafana) as ConfigMaps. Re-running it upgrades in place.
#
#   deploy/otel/kubernetes/install.sh [--kube-context <ctx>] [--namespace <ns>] [--environment <name>]
#                                     [--checks <file>] [--kind]
#
# Options:
#   --kube-context <ctx>  the kubectl/helm context (default: kind-geoassets, deploy/helm/kind's cluster)
#   --namespace <ns>      the stack's namespace (default: observability; the charts' NetworkPolicy peers name it)
#   --environment <name>  Prometheus' external label "environment" on every alert (default: kind). Alertmanager routes
#                         "local" and "kind" at any hour, every other name in business hours only
#   --checks <file>       the Collector's probes and Postgres servers (default: deploy/otel/collector/checks.kind.yaml)
#   --kind                deploy/helm/kind's cluster: create the login the Collector reads Postgres sizes with — a role
#                         geoassets_monitor with pg_monitor in geoassets-deps' Postgres, its password generated — and
#                         the Secret otel-collector-postgres. Elsewhere create that Secret yourself (README.md)
#
# Secrets it reads, never creates (but with --kind): otel-collector-postgres (username, password) and
# alertmanager-receivers (the ALERT_* keys of deploy/otel/alertmanager/alertmanager.yml) — both optional: without them the
# Postgres sizes are not read and the receivers send nowhere.
#
# Requires kubectl and helm (and openssl with --kind). Exit codes: 0 installed; 2 usage; 3 a tool is missing; 5 a release
# did not become ready.
set -euo pipefail

kube_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
otel_dir="$(cd "$kube_dir/.." && pwd)"

context="kind-geoassets"
namespace=observability
environment=kind
checks="$otel_dir/collector/checks.kind.yaml"
kind=false

prometheus_chart_version=31.0.2
loki_chart_version=21.6.5
tempo_chart_version=3.2.1
grafana_chart_version=14.7.1
collector_chart_version=0.184.3
prometheus_repo=https://prometheus-community.github.io/helm-charts
grafana_repo=https://grafana-community.github.io/helm-charts
collector_repo=https://open-telemetry.github.io/opentelemetry-helm-charts

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --kube-context) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; context="$2"; shift 2 ;;
    --namespace) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; namespace="$2"; shift 2 ;;
    --environment) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; environment="$2"; shift 2 ;;
    --checks) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; checks="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --kind) kind=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "install: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done

log() { printf '\n\033[1;36m[otel]\033[0m %s\n' "$*"; }
die() { local code="$1"; shift; printf '\033[1;31m[otel] error:\033[0m %s\n' "$*" >&2; exit "$code"; }

tools=(kubectl helm)
[[ "$kind" == false ]] || tools+=(openssl)
for tool in "${tools[@]}"; do
  command -v "$tool" >/dev/null 2>&1 || die 3 "$tool is not on the PATH"
done
[[ -f "$checks" ]] || die 2 "$checks not found"

k() { kubectl --context "$context" "$@"; }

# Creates or updates a ConfigMap from files (server-side apply: no last-applied copy of the data).
apply_configmap() {
  local name="$1"
  shift
  k create configmap "$name" -n "$namespace" "$@" --dry-run=client -o yaml \
    | k apply --server-side --force-conflicts --field-manager=geoassets-otel-install -f - >/dev/null
}

log "Namespace $namespace (Pod Security 'restricted')"
k create namespace "$namespace" --dry-run=client -o yaml | k apply -f - >/dev/null
k label namespace "$namespace" --overwrite \
  pod-security.kubernetes.io/enforce=restricted pod-security.kubernetes.io/enforce-version=latest \
  pod-security.kubernetes.io/warn=restricted pod-security.kubernetes.io/audit=restricted >/dev/null

if [[ "$kind" == true ]]; then
  log "kind: the Postgres login geoassets_monitor (pg_monitor) and the Secret otel-collector-postgres"
  password="$(k get secret otel-collector-postgres -n "$namespace" -o jsonpath='{.data.password}' 2>/dev/null | base64 --decode 2>/dev/null || true)"
  [[ -n "$password" ]] || password="$(openssl rand -hex 24)"
  # The password goes to psql on stdin (a psql variable), never onto a command line.
  printf '\\set pw %s\n%s\n' "'$password'" "$(cat <<'SQL'
SELECT format('CREATE ROLE geoassets_monitor LOGIN PASSWORD %L', :'pw')
 WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'geoassets_monitor') \gexec
SELECT format('ALTER ROLE geoassets_monitor LOGIN PASSWORD %L', :'pw') \gexec
GRANT pg_monitor TO geoassets_monitor;
SQL
)" | k exec -i -n geoassets-deps deploy/postgres -- psql -U postgres -X -q -v ON_ERROR_STOP=1 -d postgres >/dev/null \
    || die 5 "creating the monitoring role in geoassets-deps' Postgres failed"
  work="$(mktemp -d "${TMPDIR:-/tmp}/geoassets-otel.XXXXXX")"
  chmod 700 "$work"
  trap 'rm -rf "$work"' EXIT
  printf '%s' geoassets_monitor > "$work/username"
  printf '%s' "$password" > "$work/password"
  k create secret generic otel-collector-postgres -n "$namespace" --from-file=username="$work/username" \
    --from-file=password="$work/password" --dry-run=client -o yaml \
    | k apply --server-side --force-conflicts --field-manager=geoassets-otel-install -f - >/dev/null
fi

# A Postgres receiver without its login makes the Collector refuse its configuration.
if grep -q '^  postgresql/' "$checks" && ! k get secret otel-collector-postgres -n "$namespace" >/dev/null 2>&1; then
  die 2 "$checks reads Postgres, but the Secret otel-collector-postgres (username, password) is missing in $namespace"
fi

log "ConfigMaps from deploy/otel"
apply_configmap otel-collector-pipelines --from-file=relay="$otel_dir/collector/pipelines.yaml"
apply_configmap otel-collector-checks --from-file=checks.yaml="$checks"
apply_configmap alertmanager-template --from-file="$otel_dir/alertmanager/alertmanager.yml" \
  --from-file="$otel_dir/alertmanager/start.sh"
apply_configmap loki-config --from-file=config.yaml="$otel_dir/loki/loki.yaml"
apply_configmap grafana-datasources --from-file="$otel_dir/grafana/provisioning/datasources/datasources.yaml"
apply_configmap grafana-dashboard-providers --from-file="$otel_dir/grafana/provisioning/dashboards/dashboards.yaml"
dashboards=()
for file in "$otel_dir"/grafana/dashboards/*.json; do
  dashboards+=(--from-file="$file")
done
apply_configmap grafana-dashboards-geoassets "${dashboards[@]}"

# helm upgrade --install with this directory's values.
release() {
  local name="$1" chart="$2" repo="$3" version="$4"
  shift 4
  log "Release $name (chart $chart $version)"
  helm --kube-context "$context" upgrade --install "$name" "$chart" --repo "$repo" --version "$version" \
    -n "$namespace" -f "$kube_dir/values/$name.yaml" "$@" --wait --timeout 10m >/dev/null \
    || die 5 "the release $name did not become ready"
}

rules=()
for file in "$otel_dir"/alerts/*.yaml; do
  # The key is the file's name, its dots escaped for --set-file.
  rules+=(--set-file "ruleFiles.$(basename "$file" | sed 's/\./\\./g')=$file")
done
release prometheus prometheus "$prometheus_repo" "$prometheus_chart_version" "${rules[@]}" \
  --set-string "server.global.external_labels.environment=$environment"
release loki loki "$grafana_repo" "$loki_chart_version"
release tempo tempo "$grafana_repo" "$tempo_chart_version" --set-file "config=$otel_dir/tempo/tempo.yaml"
release otel-collector opentelemetry-collector "$collector_repo" "$collector_chart_version"
release grafana grafana "$grafana_repo" "$grafana_chart_version"

# The ConfigMaps' content is not part of the releases: restart what reads them so a changed file takes effect.
log "Restarting the pods that read ConfigMaps"
k rollout restart deployment/otel-collector deployment/grafana -n "$namespace" >/dev/null
k rollout restart statefulset/prometheus-alertmanager statefulset/loki -n "$namespace" >/dev/null
k rollout status deployment/otel-collector -n "$namespace" --timeout 5m >/dev/null || die 5 "otel-collector did not restart"
k rollout status deployment/grafana -n "$namespace" --timeout 5m >/dev/null || die 5 "grafana did not restart"
k rollout status statefulset/prometheus-alertmanager -n "$namespace" --timeout 5m >/dev/null || die 5 "alertmanager did not restart"
k rollout status statefulset/loki -n "$namespace" --timeout 5m >/dev/null || die 5 "loki did not restart"

k get pods -n "$namespace" -o wide
cat <<EOF

[otel] Ready. Grafana:  kubectl --context $context -n $namespace port-forward svc/grafana 3000:80
       (user admin, password: kubectl --context $context -n $namespace get secret grafana -o jsonpath='{.data.admin-password}' | base64 -d)
       Collector OTLP endpoint for the releases: http://otel-collector.$namespace.svc.cluster.local:4317
EOF
