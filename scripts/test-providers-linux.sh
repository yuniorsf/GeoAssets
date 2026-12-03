#!/usr/bin/env bash
# ==============================================================================
# XD01-529 — GDAL / Shapefile provider checks in a Linux container
# ==============================================================================
# Usage: scripts/test-providers-linux.sh
#
# Runs GeoAssets.Provider.Gdal.Tests and GeoAssets.Provider.Shapefile.Tests (the versioned fixtures of tests/fixtures/
# providers/ included) inside mcr.microsoft.com/dotnet/sdk:10.0 — the bundled MaxRev GDAL runtime's linux-<arch> natives
# instead of macOS's — to catch native drift between the two (scripts/providers-linux/run-in-container.sh). The checkout is
# bind-mounted read-only, the host's NuGet packages read-only as a fallback folder; the build happens in the container,
# which is removed afterwards. The same run is part of `scripts/test-integration.sh providers`
# (GeoAssets.Provider.Integration.Tests' LinuxNativeProviderChecksTests).
# Environment: PROVIDERS_LINUX_IMAGE (default mcr.microsoft.com/dotnet/sdk:10.0), NUGET_PACKAGES (the host's package
# folder, default ~/.nuget/packages), PROVIDERS_LINUX_FILTER (dotnet test filter inside the container).
# Exit code: the container's (dotnet test's); 3 when Docker is unreachable.
# ==============================================================================

set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
IMAGE="${PROVIDERS_LINUX_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
PACKAGES="${NUGET_PACKAGES:-${HOME}/.nuget/packages}"

if ! docker info >/dev/null 2>&1; then
    printf 'Docker is not reachable (docker info failed). Start Docker (or set DOCKER_HOST) and retry.\n' >&2
    exit 3
fi

MOUNTS=(--volume "${ROOT_DIR}:/src:ro")
if [[ -d "${PACKAGES}" ]]; then
    MOUNTS+=(--volume "${PACKAGES}:/nuget-fallback:ro")
fi

ENVIRONMENT=()
if [[ -n "${PROVIDERS_LINUX_FILTER:-}" ]]; then
    ENVIRONMENT+=(--env "PROVIDERS_LINUX_FILTER=${PROVIDERS_LINUX_FILTER}")
fi

exec docker run --rm "${MOUNTS[@]}" ${ENVIRONMENT[@]+"${ENVIRONMENT[@]}"} --entrypoint bash "${IMAGE}" /src/scripts/providers-linux/run-in-container.sh
