#!/usr/bin/env bash
# XD01-557: installs or upgrades every Helm release of one environment, in order, from a directory of values files — the
# one deploy step shared by the release workflow (.github/workflows/release.yml: staging and production on AKS),
# scripts/release-local.sh and deploy/helm/kind/up.sh (kind). Runbook: docs/runbooks/release.md.
#
#   deploy/helm/release.sh --values-dir <dir> --registry <registry> --tag <tag> [options]
#
# The releases are the values files of --values-dir (<release>.yaml), installed in this order:
#   kernel.yaml            release kernel            chart geoassets-kernel            image server (+ migrations)
#   silo-<company>.yaml    release silo-<company>    chart geoassets-kernel on top of geoassets-kernel/values-silo-<company>.yaml
#   gateway.yaml           release gateway           chart geoassets-gateway           image gateway
#   web.yaml               release web               chart geoassets-web               image web
#   neutral-operator.yaml  release neutral-operator  chart geoassets-neutral-operator  image neutral-operator (+ migrations)
#   field-service.yaml     release field-service     chart geoassets-fieldservice      image fieldservice (+ migrations)
# Silos go after the shared kernel and before the gateway that routes to them. A silo is added by its values files
# (and its gateway destination), never by a change here. Any other *.yaml file is refused; other files are ignored.
#
# Options:
#   --values-dir <dir>        the environment's values files (deploy/helm/environments/<env>, deploy/helm/kind/values)
#   --extra-values-dir <dir>  applied last when present, <dir>/<release>.yaml: what is not committed (ids, host names),
#                             written at run time by the workflow (HELM_VALUES_<RELEASE>) or the kind scripts
#   --registry <registry>     image registry: the images are <registry>/geoassets/<name>
#   --tag <tag>               the image tag (the release tag)
#   --digests-dir <dir>       pin every image by digest: <dir>/<name> holds the sha256:… of <registry>/geoassets/<name>
#                             (server, gateway, web, neutral-operator, fieldservice, migrations) — the tag is then
#                             only recorded
#   --namespace <ns>          the releases' namespace (default geoassets; it must exist)
#   --kube-context <ctx>      the kubeconfig context (default: the current one)
#   --timeout <duration>      helm --timeout: each migration Job, then the rollout (default 30m)
#   --pull-always             image.pullPolicy=Always (a re-pushed tag, as kind's up.sh uses)
#   --release <name>          only this release (repeatable, in the order above whatever the order given)
#   --description <text>      helm's release description, shown by `helm history` (default: the tag)
#   --list                    print the releases, in order, and exit
#   --dry-run                 `helm template` every release to stdout instead: renders, changes nothing
#
# Each release is `helm upgrade --install --wait --timeout`: its pre-install/pre-upgrade migration Jobs run first, one at
# a time (XD01-554), then the rollout is waited for. The first release that fails stops the run (exit 5) with its pods,
# Jobs and failed Jobs' logs printed; it stays `failed` in `helm history` and the previous pods keep serving.
#
# Exit codes: 0 every release deployed; 2 usage; 3 a missing tool or file; 5 a release failed.
set -euo pipefail

helm_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

values_dir=""
extra_dir=""
registry=""
tag=""
digests_dir=""
namespace=geoassets
context=""
timeout=30m
pull_always=false
only=()
description=""
list_only=false
dry_run=false

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

need_value() { [[ $# -ge 2 && -n "$2" ]] || { echo "release: $1 needs a value" >&2; exit 2; }; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --values-dir) need_value "$@"; values_dir="$2"; shift 2 ;;
    --extra-values-dir) need_value "$@"; extra_dir="$2"; shift 2 ;;
    --registry) need_value "$@"; registry="${2%/}"; shift 2 ;;
    --tag) need_value "$@"; tag="$2"; shift 2 ;;
    --digests-dir) need_value "$@"; digests_dir="$2"; shift 2 ;;
    --namespace) need_value "$@"; namespace="$2"; shift 2 ;;
    --kube-context) need_value "$@"; context="$2"; shift 2 ;;
    --timeout) need_value "$@"; timeout="$2"; shift 2 ;;
    --pull-always) pull_always=true; shift ;;
    --release) need_value "$@"; only+=("$2"); shift 2 ;;
    --description) need_value "$@"; description="$2"; shift 2 ;;
    --list) list_only=true; shift ;;
    --dry-run) dry_run=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "release: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done

log() { printf '\n\033[1;36m[release]\033[0m %s\n' "$*" >&2; }
die() { local code="$1"; shift; printf '\033[1;31m[release] error:\033[0m %s\n' "$*" >&2; exit "$code"; }

[[ -n "$values_dir" ]] || { usage >&2; exit 2; }
[[ -d "$values_dir" ]] || die 3 "--values-dir $values_dir is not a directory"
values_dir="$(cd "$values_dir" && pwd)"

# ── The releases of the values directory, in order ─────────────────────────────────────────────────────────────────
silos=()
for file in "$values_dir"/*.yaml; do
  [[ -e "$file" ]] || continue
  name="$(basename "$file" .yaml)"
  case "$name" in
    kernel|gateway|web|neutral-operator|field-service) ;;
    silo-*)
      [[ "$name" =~ ^silo-[a-z0-9]+$ ]] || die 3 "$file: a silo's file is silo-<company>.yaml (lowercase letters and digits)"
      [[ -f "$helm_dir/geoassets-kernel/values-$name.yaml" ]] \
        || die 3 "$file: no geoassets-kernel/values-$name.yaml (a silo's chart values: copy values-silo-coelba.yaml)"
      silos+=("$name") ;;
    *) die 3 "$file: not a release of this script (kernel, silo-<company>, gateway, web, neutral-operator, field-service)" ;;
  esac
done
releases=()
[[ -f "$values_dir/kernel.yaml" ]] && releases+=(kernel)
[[ ${#silos[@]} -eq 0 ]] || releases+=("${silos[@]}")
for name in gateway web neutral-operator field-service; do
  [[ -f "$values_dir/$name.yaml" ]] && releases+=("$name")
done
[[ ${#releases[@]} -gt 0 ]] || die 3 "no release in $values_dir"

if [[ ${#only[@]} -gt 0 ]]; then
  for name in "${only[@]}"; do
    grep -qxF -- "$name" <<< "$(printf '%s\n' "${releases[@]}")" || die 2 "--release $name: no $name.yaml in $values_dir"
  done
  selected=()
  for name in "${releases[@]}"; do
    grep -qxF -- "$name" <<< "$(printf '%s\n' "${only[@]}")" && selected+=("$name")
  done
  releases=("${selected[@]}")
fi

if [[ "$list_only" == true ]]; then
  printf '%s\n' "${releases[@]}"
  exit 0
fi

[[ -n "$registry" && -n "$tag" ]] || { echo "release: --registry and --tag are required" >&2; usage >&2; exit 2; }
command -v helm >/dev/null 2>&1 || die 3 "helm is not on the PATH"
if [[ "$dry_run" == false ]]; then
  command -v kubectl >/dev/null 2>&1 || die 3 "kubectl is not on the PATH"
fi
[[ -z "$extra_dir" || -d "$extra_dir" ]] || die 3 "--extra-values-dir $extra_dir is not a directory"
[[ -n "$description" ]] || description="$tag"

chart_of() {
  case "$1" in
    kernel|silo-*) echo geoassets-kernel ;;
    field-service) echo geoassets-fieldservice ;;
    *) echo "geoassets-$1" ;;
  esac
}
image_of() {
  case "$1" in
    kernel|silo-*) echo server ;;
    field-service) echo fieldservice ;;
    *) echo "$1" ;;
  esac
}
has_migrations() { [[ "$1" == kernel || "$1" == silo-* || "$1" == neutral-operator || "$1" == field-service ]]; }

digest_of() {
  local file="$digests_dir/$1" digest
  [[ -f "$file" ]] || die 3 "--digests-dir: no $file (the digest of $registry/geoassets/$1)"
  digest="$(tr -d '[:space:]' < "$file")"
  [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]] || die 3 "$file does not hold a sha256 digest"
  printf '%s' "$digest"
}

kube=()
[[ -z "$context" ]] || kube=(--kube-context "$context")
k() {
  if [[ -n "$context" ]]; then kubectl --context "$context" "$@"; else kubectl "$@"; fi
}

# What a failed release leaves to look at: its pods, its Jobs, and the logs of the migration Jobs that failed.
report_failure() {
  local release="$1" job
  k get pods,jobs -n "$namespace" -l "app.kubernetes.io/instance=$release" -o wide >&2 || true
  for job in $(k get jobs -n "$namespace" -l "app.kubernetes.io/instance=$release" \
      -o jsonpath='{range .items[?(@.status.failed)]}{.metadata.name}{"\n"}{end}' 2>/dev/null || true); do
    printf '\n--- logs of job/%s ---\n' "$job" >&2
    k logs -n "$namespace" "job/$job" --tail=200 >&2 || true
  done
}

for release in "${releases[@]}"; do
  chart="$(chart_of "$release")"
  image="$(image_of "$release")"
  values=()
  [[ "$release" != silo-* ]] || values+=(-f "$helm_dir/geoassets-kernel/values-$release.yaml")
  values+=(-f "$values_dir/$release.yaml")
  if [[ -n "$extra_dir" && -f "$extra_dir/$release.yaml" ]]; then
    values+=(-f "$extra_dir/$release.yaml")
  fi
  sets=(--set-string "image.repository=$registry/geoassets/$image" --set-string "image.tag=$tag")
  [[ -z "$digests_dir" ]] || sets+=(--set-string "image.digest=$(digest_of "$image")")
  [[ "$pull_always" == false ]] || sets+=(--set-string image.pullPolicy=Always)
  if has_migrations "$release"; then
    sets+=(--set-string "migrations.image.repository=$registry/geoassets/migrations" --set-string "migrations.image.tag=$tag")
    [[ -z "$digests_dir" ]] || sets+=(--set-string "migrations.image.digest=$(digest_of migrations)")
  fi

  if [[ "$dry_run" == true ]]; then
    log "helm template $release ($chart)"
    helm template "$release" "$helm_dir/$chart" -n "$namespace" "${values[@]}" "${sets[@]}"
    continue
  fi

  log "helm upgrade --install $release ($chart, $tag) in $namespace"
  started=$SECONDS
  if ! helm ${kube[@]+"${kube[@]}"} upgrade --install "$release" "$helm_dir/$chart" -n "$namespace" "${values[@]}" "${sets[@]}" \
      --wait --timeout "$timeout" --history-max 10 --description "$description"; then
    report_failure "$release"
    die 5 "release $release failed (helm history $release -n $namespace; docs/runbooks/release.md \"A release failed\")"
  fi
  printf '[release] %s deployed in %ss\n' "$release" "$((SECONDS - started))" >&2
done
