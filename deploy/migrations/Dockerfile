# syntax=docker/dockerfile:1.29.0@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
# XD01-554: the migration image — one EF Core migration bundle (`dotnet ef migrations bundle`) per chain the GeoAssets
# databases need, plus the runner deploy/migrations/migrate.sh (its table-rewrite guard) and psql. Built per release from
# the same checkout and tagged like the app images; the Helm charts' pre-install/pre-upgrade Jobs run it, one chain per
# Job (deploy/helm/README.md "Database migrations"). Build context: the repo root.
#
#   docker build -f deploy/migrations/Dockerfile -t <registry>/geoassets/migrations:<tag> .
#   docker buildx build --platform linux/amd64,linux/arm64 -f deploy/migrations/Dockerfile -t … --push .   # AKS + kind
#
# The bundles are framework-dependent for the target architecture (TARGETARCH → linux-x64 / linux-arm64) and run on the
# same pinned ASP.NET Core runtime as the hosts: the kernel's chains start GeoAssets.Server's Program up to Build() to
# get their DbContext (no design-time factory), which needs the ASP.NET Core shared framework.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4 AS bundles
ARG TARGETARCH
# The same protoc override as the host images (Grpc.Tools' arm64 protoc segfaults on Docker Desktop VM kernels).
RUN apt-get update && \
    apt-get install -y --no-install-recommends protobuf-compiler && \
    rm -rf /var/lib/apt/lists/*
# dotnet-ef at the repo's EF Core version (Microsoft.EntityFrameworkCore 10.0.7).
RUN dotnet tool install --tool-path /tools dotnet-ef --version 10.0.7
WORKDIR /src
COPY --parents GeoAssets.sln Directory.Build.props BannedSymbols.txt .editorconfig global.json build/GeoAssets.ProviderPlugins.targets **/*.csproj ./
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked \
    case "$TARGETARCH" in \
      amd64) RID=linux-x64 ;; \
      arm64) RID=linux-arm64 ;; \
      *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac && \
    for p in apps/GeoAssets.Server apps/GeoAssets.NeutralOperator.Server providers/GeoAssets.Provider.PostgreSQL \
             verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence apps/GeoAssets.FieldService.Server \
             verticals/FieldService/GeoAssets.FieldService.Persistence; do \
      dotnet restore "$p" -r "$RID" -p:IncludeGdalPlugin=false || exit 1; \
    done
COPY . .
# Design time (bundling) builds each startup project and, for GeoAssets.Server's contexts, starts its host up to Build():
# Production settings, no module, connection strings that are never opened. MSBuild reads the environment as properties,
# so the bundles' own builds take the protoc override and leave the GDAL plugin out too.
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_ENVIRONMENT=Production \
    GeoAssets__Modules__0= \
    GeoAssets__Modules__1= \
    GeoAssets__Modules__2= \
    ConnectionStrings__GeoAssets="Host=unused;Database=unused;Username=unused;Password=unused" \
    ConnectionStrings__NeutralOperator="Host=unused;Database=unused;Username=unused;Password=unused" \
    ConnectionStrings__FieldService="Host=unused;Database=unused;Username=unused;Password=unused" \
    GeoCoreServer__BaseUrl=http://unused \
    Protobuf_ProtocFullPath=/usr/bin/protoc \
    IncludeGdalPlugin=false \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
# FieldService.Server's database (XD01-616) runs field-service-service-orders, then the neutral-operator bundle (the same
# NeutralOperatorDbContext chain, on that database), then field-service.
# Each chain: /migrations/<chain>/efbundle, the startup project's appsettings.json (the bundle's content root is its
# working directory), chain.conf (its history table, for the guard) and, when the chain's migrations directory has one,
# table-rewrites.txt — whose every entry must name a migration of that directory, or the build fails.
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked \
    set -e; \
    case "$TARGETARCH" in \
      amd64) RID=linux-x64 ;; \
      arm64) RID=linux-arm64 ;; \
      *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac; \
    bundle() { \
      chain="$1"; project="$2"; context="$3"; migrations="$4"; history="$5"; \
      echo "== $chain: $context ($project)"; \
      mkdir -p "/migrations/$chain"; \
      /tools/dotnet-ef migrations bundle --configuration Release --project "$project" --startup-project "$project" \
        --context "$context" --target-runtime "$RID" --output "/migrations/$chain/efbundle" --force; \
      if [ -f "$project/appsettings.json" ]; then cp "$project/appsettings.json" "/migrations/$chain/"; fi; \
      printf 'context=%s\nhistory_table=%s\n' "$context" "$history" > "/migrations/$chain/chain.conf"; \
      if [ -f "$migrations/table-rewrites.txt" ]; then \
        grep -Ev '^[[:space:]]*(#|$)' "$migrations/table-rewrites.txt" | while read -r id table rest; do \
          if [ ! -f "$migrations/$id.cs" ] || [ -z "$table" ] || [ -n "$rest" ]; then \
            echo "$migrations/table-rewrites.txt: '$id $table $rest' is not '<migration id of $migrations> <table>'" >&2; exit 1; \
          fi; \
        done; \
        cp "$migrations/table-rewrites.txt" "/migrations/$chain/"; \
      fi; \
    }; \
    kernel_history='public."__EFMigrationsHistory"'; \
    bundle kernel-geoassets providers/GeoAssets.Provider.PostgreSQL GeoAssetsDbContext \
      providers/GeoAssets.Provider.PostgreSQL/Migrations "$kernel_history"; \
    bundle kernel-identity apps/GeoAssets.Server GeoIdentityDbContext apps/GeoAssets.Server/Migrations "$kernel_history"; \
    bundle kernel-service-orders apps/GeoAssets.Server ServiceOrderDbContext apps/GeoAssets.Server/Migrations "$kernel_history"; \
    bundle kernel-projects apps/GeoAssets.Server ProjectDbContext apps/GeoAssets.Server/Migrations "$kernel_history"; \
    bundle neutral-operator-service-orders apps/GeoAssets.NeutralOperator.Server ServiceOrderDbContext \
      apps/GeoAssets.NeutralOperator.Server/Migrations "$kernel_history"; \
    bundle neutral-operator verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence NeutralOperatorDbContext \
      verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence/Migrations \
      'neutral_operator."__EFMigrationsHistory_neutral_operator"'; \
    bundle field-service-service-orders apps/GeoAssets.FieldService.Server ServiceOrderDbContext \
      apps/GeoAssets.FieldService.Server/Migrations "$kernel_history"; \
    bundle field-service verticals/FieldService/GeoAssets.FieldService.Persistence FieldServiceDbContext \
      verticals/FieldService/GeoAssets.FieldService.Persistence/Migrations \
      'field_service."__EFMigrationsHistory_field_service"'; \
    ls -l /migrations/*

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:12b1135f5f8b3c0a214f2a680ff2033dff4f684f445d6c697d9524ceeb303586
# psql and pg_isready for the runner's checks (the bundles themselves connect through Npgsql).
RUN apt-get update && \
    apt-get install -y --no-install-recommends postgresql-client && \
    rm -rf /var/lib/apt/lists/*
COPY --from=bundles /migrations/ /migrations/
COPY --chmod=0755 deploy/migrations/migrate.sh /usr/local/bin/geoassets-migrate
# What the kernel's host needs to reach Build() inside a bundle (as at design time above); the runner sets the real
# connection strings. No GSS probe (the hosts' XD01-469 setting); a single-file bundle extracts into the writable /tmp.
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_ENVIRONMENT=Production \
    GeoAssets__Modules__0= \
    GeoAssets__Modules__1= \
    GeoAssets__Modules__2= \
    GeoCoreServer__BaseUrl=http://unused \
    PGGSSENCMODE=disable \
    DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/dotnet-bundle
# The image's unprivileged "app" user (APP_UID 1654), as the hosts; the Jobs mount a writable /tmp only.
USER $APP_UID
ENTRYPOINT ["geoassets-migrate"]
