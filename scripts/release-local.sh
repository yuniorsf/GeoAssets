#!/usr/bin/env bash
# XD01-557: the local equivalent of .github/workflows/release.yml, against the kind cluster of deploy/helm/kind — so a
# release is rehearsed while GitHub Actions cannot run on this repository. The same three steps as the workflow:
#   1. build every image once (kernel, gateway, Web, NeutralOperator.Server, FieldService.Server, migrations) from this
#      checkout and push it to kind's registry as localhost:5001/geoassets/<name>:<tag> and :<commit SHA>, with OCI
#      labels naming both;
#   2. deploy those digests with deploy/helm/release.sh — every release of deploy/helm/kind/values, in order, each
#      `helm upgrade --install --wait` after its migration Jobs;
#   3. the smoke check, deploy/helm/smoke.sh, through the gateway (http://api.localhost:8081) and in the cluster.
# Runbook: docs/runbooks/release.md.
#
#   scripts/release-local.sh <tag> [--env-root <dir>] [--with-gdal] [--allow-dirty] [--skip-checks]
#
#   <tag>            the release tag, as the workflow takes it: v followed by letters, digits, '.', '_' or '-'
#                    (at most 128 characters, a valid image tag). No git tag is created or pushed; when a local git tag
#                    of that name exists it must point at the checkout's commit.
#   --env-root <dir> the checkout whose git-ignored deploy/{server,web,neutral-operator}/.env hold the CIAM settings, as
#                    for up.sh (default: this checkout) — they stand in for the workflow's HELM_VALUES_<RELEASE>
#   --with-gdal      build the kernel with the GDAL plugin (the workflow's images have it; kind's default is without)
#   --allow-dirty    release uncommitted changes: the SHA tag is then <commit SHA>-dirty
#   --skip-checks    skip deploy/helm/check.sh (helm lint + kubeconform) before building
#
# The cluster, its registry, namespaces, Postgres, the Service Bus emulator and the Secrets are the environment, not the
# release: deploy/helm/kind/up.sh creates them once (as Terraform and Key Vault do for staging and production).
#
# Exit codes: 0 released and checked; 2 usage; 3 a prerequisite is missing; 4 an image build failed; 5 a release failed;
# 6 the smoke check failed.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
helm_dir="$repo_root/deploy/helm"
kind_dir="$helm_dir/kind"
# shellcheck source=SCRIPTDIR/../deploy/helm/kind/lib.sh
source "$kind_dir/lib.sh"

context=kind-geoassets
registry=localhost:5001
namespace=geoassets

tag=""
env_root="$repo_root"
include_gdal=false
allow_dirty=false
checks=true

usage() {
  sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --env-root) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; env_root="$(cd "$2" && pwd)"; shift 2 ;;
    --with-gdal) include_gdal=true; shift ;;
    --allow-dirty) allow_dirty=true; shift ;;
    --skip-checks) checks=false; shift ;;
    -h|--help) usage; exit 0 ;;
    -*) echo "release-local: unknown option '$1'" >&2; usage >&2; exit 2 ;;
    *) [[ -z "$tag" ]] || { echo "release-local: one tag only" >&2; exit 2; }; tag="$1"; shift ;;
  esac
done

log() { printf '\n\033[1;35m[release-local]\033[0m %s\n' "$*"; }
die() { local code="$1"; shift; printf '\033[1;31m[release-local] error:\033[0m %s\n' "$*" >&2; exit "$code"; }

[[ -n "$tag" ]] || { usage >&2; exit 2; }
# The workflow's rule (.github/workflows/release.yml, job "prepare").
[[ "$tag" =~ ^v[0-9A-Za-z][0-9A-Za-z._-]{0,126}$ ]] || die 2 "'$tag' is not a release tag: v, then letters, digits, '.', '_' or '-'"

for tool in git docker kubectl helm pulumi curl jq; do
  command -v "$tool" >/dev/null 2>&1 || die 3 "$tool is not on the PATH"
done
k() { kubectl --context "$context" "$@"; }
k get namespace "$namespace" >/dev/null 2>&1 \
  || die 3 "no namespace $namespace in the kind cluster (context $context): run deploy/helm/kind/up.sh once first"
curl -fsS -o /dev/null --max-time 5 "http://$registry/v2/" || die 3 "the registry $registry does not answer: run deploy/helm/kind/up.sh once first"

commit="$(git -C "$repo_root" rev-parse HEAD)"
sha_tag="$commit"
if [[ -n "$(git -C "$repo_root" status --porcelain)" ]]; then
  [[ "$allow_dirty" == true ]] || die 2 "the checkout has uncommitted changes: commit them, or --allow-dirty"
  sha_tag="$commit-dirty"
fi
if tagged="$(git -C "$repo_root" rev-parse -q --verify "refs/tags/$tag^{commit}" 2>/dev/null)" && [[ "$tagged" != "$commit" ]]; then
  die 2 "the git tag $tag points at $tagged, not at the checkout's $commit: check it out first"
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/geoassets-release.XXXXXX")"
chmod 700 "$work"
trap 'rm -rf "$work"' EXIT

timings=()
step_started=$SECONDS
step_done() { timings+=("$(printf '%-34s %4ss' "$1" "$((SECONDS - step_started))")"); step_started=$SECONDS; }
release_started=$SECONDS

if [[ "$checks" == true ]]; then
  log "Static checks (deploy/helm/check.sh)"
  "$helm_dir/check.sh"
  step_done "static checks"
fi

# ── 1. Build once, push under the tag and the commit SHA ───────────────────────────────────────────────────────────
log "1. Images $registry/geoassets/*:$tag and :$sha_tag (commit $commit)"
created="$(git -C "$repo_root" log -1 --format=%cI HEAD)"
mkdir -p "$work/digests"
for name in $(kind_image_names); do
  dockerfile="$(kind_dockerfile "$name")"
  build_args=()
  [[ "$name" != server ]] || build_args=(--build-arg "INCLUDE_GDAL_PLUGIN=$include_gdal")
  echo "-- $name ($dockerfile)"
  docker build -f "$repo_root/$dockerfile" \
    -t "$registry/geoassets/$name:$tag" -t "$registry/geoassets/$name:$sha_tag" \
    --label "org.opencontainers.image.version=$tag" --label "org.opencontainers.image.revision=$commit" \
    --label "org.opencontainers.image.created=$created" --label "org.opencontainers.image.title=geoassets/$name" \
    ${build_args[@]+"${build_args[@]}"} "$repo_root" || die 4 "building $name failed"
  for ref in "$tag" "$sha_tag"; do
    docker push --quiet "$registry/geoassets/$name:$ref" >/dev/null || die 4 "pushing $name:$ref failed"
  done
  digest="$(kind_registry_digest "$registry" "geoassets/$name" "$tag")"
  [[ "$digest" =~ ^sha256:[0-9a-f]{64}$ ]] || die 4 "no digest for $registry/geoassets/$name:$tag"
  [[ "$(kind_registry_digest "$registry" "geoassets/$name" "$sha_tag")" == "$digest" ]] \
    || die 4 "$name:$tag and $name:$sha_tag are different images"
  printf '%s\n' "$digest" > "$work/digests/$name"
  echo "   $registry/geoassets/$name@$digest"
done
step_done "1. build + push"

# ── 2. Deploy the digests via Pulumi (workloads/kind stack) ────────────────────────────────────────────────────────
log "2. pulumi up (workloads/kind, every release by digest)"
for file in "$env_root/deploy/server/.env" "$env_root/deploy/web/.env" "$env_root/deploy/neutral-operator/.env"; do
  [[ -f "$file" ]] || printf '[release-local] warning: %s not found: its CIAM settings stay appsettings.json'"'"'s placeholders\n' "$file" >&2
done
kind_write_release_values "$work/values" "$env_root" "$kind_dir/values"
pulumi_workloads_dir="$repo_root/deploy/pulumi/src/GeoAssets.Deploy.Workloads"
(
  export PULUMI_BACKEND_URL="${PULUMI_BACKEND_URL:-file://$repo_root/.local/pulumi-kind}"
  export PULUMI_CONFIG_PASSPHRASE="${PULUMI_CONFIG_PASSPHRASE:-}"
  export GEOASSETS_EXTRA_VALUES_DIR="$work/values"
  export GEOASSETS_DIGESTS_DIR="$work/digests"
  export GEOASSETS_REGISTRY="$registry"
  export GEOASSETS_IMAGE_TAG="$tag"
  export GEOASSETS_PULL_ALWAYS=false
  export GEOASSETS_RELEASE_DESCRIPTION="$tag ($sha_tag)"
  mkdir -p "$repo_root/.local/pulumi-kind"
  cd "$pulumi_workloads_dir"
  pulumi stack select kind 2>/dev/null || pulumi stack init kind
  pulumi up --yes --diff
) || exit 5
step_done "2. pulumi up (every release)"

# ── 3. Smoke check ─────────────────────────────────────────────────────────────────────────────────────────────────
log "3. Smoke check"
"$helm_dir/smoke.sh" --gateway-url http://api.localhost:8081 --web-url http://localhost:8081 --namespace "$namespace" \
  --kube-context "$context" --digests-dir "$work/digests" || exit 6
step_done "3. smoke check"

log "Released $tag ($sha_tag) to kind in $((SECONDS - release_started))s"
printf '  %s\n' "${timings[@]}"
helm --kube-context "$context" list -n "$namespace"
