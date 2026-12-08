#!/usr/bin/env bash
# Static verification for GeoAssets Pulumi IaC, Helm charts, and GitHub Actions workflows.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"

echo "== 1. Build & test Pulumi .NET solution"
dotnet build "$repo_root/deploy/pulumi/GeoAssets.Deploy.sln" --configuration Release
dotnet test "$repo_root/deploy/pulumi/GeoAssets.Deploy.sln" --no-build --configuration Release --verbosity normal

echo "== 2. Helm chart lint & kubeconform"
"$repo_root/deploy/helm/check.sh"

if command -v actionlint >/dev/null 2>&1; then
  echo "== 3. GitHub Actions lint (actionlint)"
  (cd "$repo_root" && actionlint .github/workflows/infra.yml .github/workflows/release.yml)
fi

echo "All deployment checks passed."
