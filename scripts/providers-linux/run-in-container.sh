#!/usr/bin/env bash
# ==============================================================================
# XD01-529 — the native provider checks, inside a Linux container
# ==============================================================================
# Runs inside mcr.microsoft.com/dotnet/sdk:10.0 (started by scripts/test-providers-linux.sh or by
# GeoAssets.Provider.Integration.Tests' LinuxNativeProviderChecksTests) with the checkout bind-mounted read-only at /src
# and, when the host has one, its NuGet package folder read-only at /nuget-fallback. Copies the projects it needs (no
# bin/obj) into the container's own /work, then runs GeoAssets.Provider.Gdal.Tests (the GDAL native runtime: FlatGeobuf,
# GeoParquet, the PMTiles archive writer, COG, File Geodatabase, the versioned fixtures) and
# GeoAssets.Provider.Shapefile.Tests (shapefile import, the versioned fixture) on the container's linux-<arch> runtime —
# nothing is written to the checkout.
# Exit code: dotnet test's (0 = every test passed).
# ==============================================================================

set -euo pipefail

SRC="${SRC:-/src}"
WORK="${WORK:-/work}"
# Architecture tests (GdalNativeBoundaryTests) scan the whole checkout's sources, which this copy doesn't hold; they are
# source checks, run natively by the architecture stage, not native-runtime ones.
FILTER="${PROVIDERS_LINUX_FILTER:-Category!=Integration&Category!=E2E&Category!=RequiresiOS&Category!=Architecture}"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
if [[ -d /nuget-fallback ]]; then
    # The host's packages are used where they are; anything missing is restored into the container.
    export NUGET_FALLBACK_PACKAGES=/nuget-fallback
fi

printf 'providers-linux: %s %s, .NET SDK %s\n' "$(uname -s)" "$(uname -m)" "$(dotnet --version)"

mkdir -p "${WORK}"
tar -C "${SRC}" --exclude='bin' --exclude='obj' -cf - \
    Directory.Build.props BannedSymbols.txt global.json .editorconfig \
    core providers \
    tests/fixtures \
    tests/GeoAssets.Provider.Gdal.Tests tests/GeoAssets.Provider.PMTiles.Tests tests/GeoAssets.Provider.Shapefile.Tests \
    | tar -C "${WORK}" -xf -

cd "${WORK}"
STATUS=0
for project in tests/GeoAssets.Provider.Gdal.Tests tests/GeoAssets.Provider.Shapefile.Tests; do
    printf 'providers-linux: dotnet test %s --filter "%s"\n' "${project}" "${FILTER}"
    dotnet test "${project}" --filter "${FILTER}" --logger "console;verbosity=minimal" || STATUS=$?
done

printf 'providers-linux: exit %s\n' "${STATUS}"
exit "${STATUS}"
