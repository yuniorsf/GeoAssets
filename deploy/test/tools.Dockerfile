# syntax=docker/dockerfile:1.29.0@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
# XD01-531: the test stack's one-shot tools image — every EF Core migration chain the hosts do not apply at startup,
# rendered to plain SQL at build time (`dotnet ef migrations script`, from migration 0), plus psql and openssl to apply them
# and to write the stack's PKI. Build context: the repo root (deploy/docker-compose.test.yaml, service "migrate").
#
# The scripts come from the same checkout as the host images, so a migration added by a ticket is in the next build. The
# runner scripts and seed data are bind-mounted from deploy/test/ at run time (deploy/test/ is in .dockerignore, so
# editing them never rebuilds this or any host image).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:bef136a371963aaa46ec97882845ef6f54dec15728bb4b128b1c2a400ffbc9b4 AS sql
# The same protoc override as the host images (Grpc.Tools' arm64 protoc segfaults on Docker Desktop VM kernels).
RUN apt-get update && \
    apt-get install -y --no-install-recommends protobuf-compiler && \
    rm -rf /var/lib/apt/lists/*
# dotnet-ef at the repo's EF Core version (Microsoft.EntityFrameworkCore 10.0.7).
RUN dotnet tool install --tool-path /tools dotnet-ef --version 10.0.7
WORKDIR /src
COPY --parents GeoAssets.sln Directory.Build.props BannedSymbols.txt .editorconfig global.json build/GeoAssets.ProviderPlugins.targets **/*.csproj ./
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked \
    for p in apps/GeoAssets.Server apps/GeoAssets.NeutralOperator.Server apps/GeoAssets.FieldService.Server; do \
      dotnet restore "$p" -p:IncludeGdalPlugin=false || exit 1; \
    done
COPY . .
# Design time builds and starts each startup project's host up to Build(): Production settings, no module, a connection
# string that is never opened (scripting connects to nothing).
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_ENVIRONMENT=Production \
    GeoAssets__Modules__0= \
    GeoAssets__Modules__1= \
    GeoAssets__Modules__2= \
    ConnectionStrings__GeoAssets="Host=unused;Database=unused;Username=unused;Password=unused" \
    ConnectionStrings__NeutralOperator="Host=unused;Database=unused;Username=unused;Password=unused" \
    ConnectionStrings__FieldService="Host=unused;Database=unused;Username=unused;Password=unused" \
    GeoCoreServer__BaseUrl=http://unused \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked \
    set -e; \
    for p in apps/GeoAssets.Server apps/GeoAssets.NeutralOperator.Server apps/GeoAssets.FieldService.Server; do \
      dotnet build "$p" -c Release -p:IncludeGdalPlugin=false -p:Protobuf_ProtocFullPath=/usr/bin/protoc -nologo -v q; \
    done; \
    mkdir -p /sql; \
    script() { \
      /tools/dotnet-ef migrations script --no-build --configuration Release --project "$2" --startup-project "$2" --context "$3" -o "/sql/$1.sql"; \
      sed -i '1s/^\xEF\xBB\xBF//' "/sql/$1.sql"; \
    }; \
    script geoassets             providers/GeoAssets.Provider.PostgreSQL GeoAssetsDbContext; \
    script kernel-identity       apps/GeoAssets.Server GeoIdentityDbContext; \
    script kernel-service-orders apps/GeoAssets.Server ServiceOrderDbContext; \
    script kernel-projects       apps/GeoAssets.Server ProjectDbContext; \
    script no-service-orders     apps/GeoAssets.NeutralOperator.Server ServiceOrderDbContext; \
    script neutral-operator      verticals/NeutralOperator/GeoAssets.NeutralOperator.Persistence NeutralOperatorDbContext; \
    script fs-service-orders     apps/GeoAssets.FieldService.Server ServiceOrderDbContext; \
    script field-service         verticals/FieldService/GeoAssets.FieldService.Persistence FieldServiceDbContext; \
    ls -l /sql

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:12b1135f5f8b3c0a214f2a680ff2033dff4f684f445d6c697d9524ceeb303586
RUN apt-get update && \
    apt-get install -y --no-install-recommends postgresql-client && \
    rm -rf /var/lib/apt/lists/*
COPY --from=sql /sql/ /opt/geoassets-test/migrations/
