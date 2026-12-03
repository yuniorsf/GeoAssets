#!/usr/bin/env bash
# XD01-531: the test stack's database bootstrap, run by the one-shot services `migrate` and `seed` of
# deploy/docker-compose.test.yaml in the tools image (deploy/test/tools.Dockerfile), before any host starts.
#
#   bootstrap.sh migrate   creates the databases and applies, in order, every EF Core chain the hosts don't apply at
#                          startup (deploy/server/README.md, deploy/neutral-operator/README.md, CLAUDE.md "Migrations"):
#     geoassets, geoassets_cemar, geoassets_coelba (the kernel and the two silos — the same four chains as
#       deploy/distributor-silo/provision-database.sh): GeoAssetsDbContext, GeoIdentityDbContext (before the next: the
#       ServiceOrders RLS policies read "OrganizationGrants"), ServiceOrderDbContext (kernel), ProjectDbContext
#     geoassets_neutral_operator: ServiceOrderDbContext (NeutralOperator.Server), NeutralOperatorDbContext
#     geoassets_field_service:    ServiceOrderDbContext (FieldService.Server), NeutralOperatorDbContext, FieldServiceDbContext
#   bootstrap.sh seed      applies deploy/test/db/seed/<file>.sql to its database (organizations, memberships, poles)
#
# The scripts are plain `dotnet ef migrations script` output from migration 0 (no --idempotent), so a database is
# migrated once: one that already holds a "__EFMigrationsHistory" table is skipped (a stack restarted with --keep).
# Connection: the libpq variables PGHOST, PGUSER, PGPASSWORD.
set -euo pipefail

migrations=/opt/geoassets-test/migrations
seed_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/seed"

psql_on() {
  local db="$1"
  shift
  psql -X -q -v ON_ERROR_STOP=1 -d "$db" "$@"
}

wait_for_postgres() {
  local attempt=0
  until pg_isready -q -d postgres; do
    attempt=$((attempt + 1))
    if (( attempt >= 120 )); then
      echo "bootstrap: Postgres at ${PGHOST:-?} not ready after 120 s" >&2
      exit 1
    fi
    sleep 1
  done
}

ensure_database() {
  local db="$1"
  if [[ "$(psql_on postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '${db}'")" != "1" ]]; then
    psql_on postgres -c "CREATE DATABASE \"${db}\""
  fi
}

migrate_database() {
  local db="$1"
  shift
  ensure_database "$db"
  if [[ "$(psql_on "$db" -tAc "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL")" == "t" ]]; then
    echo "bootstrap: ${db} is already migrated: skipping it"
    return
  fi
  local chain
  for chain in "$@"; do
    echo "bootstrap: ${db} <- ${chain}"
    psql_on "$db" -f "${migrations}/${chain}.sql" >/dev/null
  done
}

case "${1:-}" in
  migrate)
    wait_for_postgres
    kernel_chains=(geoassets kernel-identity kernel-service-orders kernel-projects)
    migrate_database geoassets "${kernel_chains[@]}"
    migrate_database geoassets_cemar "${kernel_chains[@]}"
    migrate_database geoassets_coelba "${kernel_chains[@]}"
    migrate_database geoassets_neutral_operator no-service-orders neutral-operator
    migrate_database geoassets_field_service fs-service-orders neutral-operator field-service
    echo "bootstrap: migrations applied"
    ;;
  seed)
    wait_for_postgres
    psql_on geoassets -f "${seed_dir}/kernel.sql" >/dev/null
    psql_on geoassets_cemar -f "${seed_dir}/silo-cemar.sql" >/dev/null
    psql_on geoassets_coelba -f "${seed_dir}/silo-coelba.sql" >/dev/null
    echo "bootstrap: seed data applied"
    ;;
  *)
    echo "Usage: $0 migrate|seed" >&2
    exit 2
    ;;
esac
