#!/usr/bin/env bash
# Provisions one company silo's database (XD01-447): creates geoassets_<company> when it does not exist yet, then applies
# the kernel's four EF Core migration chains in the order the server tests migrate a fresh database
# (tests/GeoAssets.Server.Tests/Routing/ServerHostFixture.cs):
#
#   1. GeoAssetsDbContext     (assets / PostGIS)  — the silo would also migrate it at startup (catalog pool); applied here
#                                                   so the database is complete before the first start
#   2. GeoIdentityDbContext   (identity, roles, organizations, grants) — not migrated at startup; before 3: the
#                                                   ServiceOrders row-level-security policies select from "OrganizationGrants"
#   3. ServiceOrderDbContext  (workflow tables, outbox/inbox, target ledger) — not migrated at startup
#   4. ProjectDbContext       (projects) — not migrated at startup
#
# Re-runnable: an existing database is kept and `dotnet ef database update` applies only what is pending.
#
# Usage, from anywhere in the repo checkout:
#   deploy/distributor-silo/provision-database.sh <company>        e.g. coelba
#
# Two layouts (XD01-552), read from the company's env file (SILO_ENV_FILE, default deploy/distributor-silo/<company>.env):
#   shared  the database lives in the deploy/server Postgres container (PostgresL, host port 5433); the password is
#           POSTGRES_PASSWORD of deploy/server/.env. The default.
#   own     COMPOSE_PROFILES lists own-postgres: the company's own container geoasset-postgres-<company> (host port
#           SILO_POSTGRES_PORT, default 5440), started by the silo's Compose file; the password is the env file's
#           POSTGRES_PASSWORD. Start that container first:
#             docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/<company>.env up -d silo-postgres
#
# Environment (all optional):
#   SILO_ENV_FILE       the company's env file, read for the layout          (default: deploy/distributor-silo/<company>.env)
#   SERVER_ENV_FILE     shared layout: the deploy/server env file holding POSTGRES_PASSWORD (default: deploy/server/.env)
#   POSTGRES_PASSWORD   used instead of reading either env file
#   POSTGRES_CONTAINER  the Postgres container            (default: PostgresL shared, geoasset-postgres-<company> own)
#   POSTGRES_HOST_PORT  its published host port, for dotnet ef (default: 5433 shared, SILO_POSTGRES_PORT or 5440 own)
#   MIGRATION_COMMAND_TIMEOUT  seconds one migration statement may run (default: 1800; 0 = no limit). Npgsql's default
#                       30 s is too short for a migration that rewrites geo_entity on a large company (XD01-449: the
#                       geom_3857 generated column of XD01-432 on COELBA's 784 k features).
#
# Requires docker and the dotnet-ef tool (`dotnet tool install --global dotnet-ef`). Prints no secret.
set -euo pipefail

usage() {
  echo "Usage: $0 <company>   (lowercase letters, digits and '_', starting with a letter; e.g. coelba)" >&2
  exit 1
}

[[ $# -eq 1 ]] || usage
company="$1"
[[ "$company" =~ ^[a-z][a-z0-9_]{0,39}$ ]] || usage

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"
silo_env_file="${SILO_ENV_FILE:-$script_dir/${company}.env}"
database="geoassets_${company}"

# The last NAME= line of an env file, surrounding quotes removed (empty when the file or the line is missing).
env_value() {
  local file="$1" name="$2" value
  [[ -r "$file" ]] || return 0
  value="$(sed -n "s/^[[:space:]]*${name}[[:space:]]*=[[:space:]]*//p" "$file" | tail -n 1)"
  value="${value%$'\r'}"
  if [[ "$value" == \"*\" || "$value" == \'*\' ]]; then
    value="${value:1:${#value}-2}"
  fi
  printf '%s' "$value"
}

if [[ ",$(env_value "$silo_env_file" COMPOSE_PROFILES | tr -d ' ')," == *,own-postgres,* ]]; then
  layout=own
  password_file="$silo_env_file"
  postgres_container="${POSTGRES_CONTAINER:-geoasset-postgres-${company}}"
  own_port="$(env_value "$silo_env_file" SILO_POSTGRES_PORT)"
  postgres_host_port="${POSTGRES_HOST_PORT:-${own_port:-5440}}"
  start_hint="start it: docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file $silo_env_file up -d silo-postgres"
else
  layout=shared
  password_file="${SERVER_ENV_FILE:-$repo_root/deploy/server/.env}"
  postgres_container="${POSTGRES_CONTAINER:-PostgresL}"
  postgres_host_port="${POSTGRES_HOST_PORT:-5433}"
  start_hint="start deploy/server first (see deploy/server/README.md)"
fi
echo "Layout: ${layout} (container ${postgres_container}, host port ${postgres_host_port})."

# The password: the environment's, else the layout's env file. Never printed.
password="${POSTGRES_PASSWORD:-}"
if [[ -z "$password" ]]; then
  [[ -r "$password_file" ]] || { echo "Cannot read $password_file (set POSTGRES_PASSWORD)." >&2; exit 2; }
  password="$(env_value "$password_file" POSTGRES_PASSWORD)"
fi
[[ -n "$password" ]] || { echo "POSTGRES_PASSWORD is empty in $password_file." >&2; exit 2; }
export PGPASSWORD="$password"

command -v docker >/dev/null || { echo "docker is not on the PATH." >&2; exit 2; }
dotnet ef --version >/dev/null 2>&1 || { echo "dotnet-ef is missing: dotnet tool install --global dotnet-ef" >&2; exit 2; }

if [[ "$(docker inspect -f '{{.State.Running}}' "$postgres_container" 2>/dev/null || true)" != "true" ]]; then
  echo "The Postgres container '$postgres_container' is not running: ${start_hint}." >&2
  exit 2
fi

# psql inside the container (PGPASSWORD passed by name, so its value never appears on a command line).
psql_in_container() {
  docker exec -e PGPASSWORD -e PGAPPNAME=geoassets-provision-database "$postgres_container" psql -v ON_ERROR_STOP=1 -U postgres -d postgres "$@"
}

attempt=0
until docker exec "$postgres_container" pg_isready -U postgres >/dev/null 2>&1; do
  attempt=$((attempt + 1))
  if [[ $attempt -ge 60 ]]; then
    echo "$postgres_container did not accept connections after 60 attempts." >&2
    exit 2
  fi
  sleep 1
done

if [[ "$(psql_in_container -tAc "SELECT 1 FROM pg_database WHERE datname = '${database}'")" == "1" ]]; then
  echo "Database ${database} already exists: keeping it."
else
  psql_in_container -qc "CREATE DATABASE \"${database}\""
  echo "Created database ${database}."
fi

# The silo database as ConnectionStrings:GeoAssets, which both design-time paths read: GeoAssetsDbContextFactory (the
# provider project) and GeoAssets.Server's own host (dotnet ef builds and starts its Program up to Build()) — the latter
# with Production settings and no module (the module list reader skips blank entries).
connection="Host=localhost;Port=${postgres_host_port};Database=${database};Username=postgres;Password=${password};Command Timeout=${MIGRATION_COMMAND_TIMEOUT:-1800}"
export ASPNETCORE_ENVIRONMENT=Production
export DOTNET_ENVIRONMENT=Production
export GeoAssets__Modules__0=
export GeoAssets__Modules__1=
export GeoAssets__Modules__2=
export ConnectionStrings__GeoAssets="$connection"

cd "$repo_root"
echo "Applying GeoAssetsDbContext to ${database}…"
dotnet ef database update \
  --project providers/GeoAssets.Provider.PostgreSQL \
  --startup-project providers/GeoAssets.Provider.PostgreSQL \
  --context GeoAssetsDbContext \
  --connection "$connection"

for context in GeoIdentityDbContext ServiceOrderDbContext ProjectDbContext; do
  echo "Applying ${context} to ${database}…"
  dotnet ef database update \
    --project apps/GeoAssets.Server \
    --startup-project apps/GeoAssets.Server \
    --context "$context" \
    --connection "$connection"
done

applied="$(docker exec -e PGPASSWORD -e PGAPPNAME=geoassets-provision-database "$postgres_container" psql -v ON_ERROR_STOP=1 -U postgres -d "$database" -tAc \
  'SELECT count(*) FROM "__EFMigrationsHistory"')"
echo "Done: ${database} has ${applied} applied migration(s). Start the silo: see deploy/distributor-silo/README.md."
