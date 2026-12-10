#!/usr/bin/env bash
# Moves one company silo's database from the deploy/server Postgres (PostgresL) into the company's own Postgres container
# (XD01-552): pg_dump in directory format, then pg_restore, both run inside the own container (same Postgres 16 tools) over
# geoassets_default, in parallel jobs. The source database is never changed or dropped: it stays as the rollback until you
# drop it yourself (README.md "Own Postgres").
#
# Before: the company's env file asks for its own container (COMPOSE_PROFILES=own-postgres), and that container runs:
#   docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/<company>.env up -d silo-postgres
# Stop the silo first (`… stop kernel-silo`): a write between the dump and the switch is lost.
# After: provision-database.sh <company> (a no-op unless a migration is pending), then recreate the silo, which now
# connects to POSTGRES_HOST=geoasset-postgres-<company>.
#
# Usage, from anywhere in the repo checkout:
#   deploy/distributor-silo/move-database.sh <company>        e.g. coelba
#
# Environment (all optional):
#   SILO_ENV_FILE      the company's env file, holding its own POSTGRES_PASSWORD (default: deploy/distributor-silo/<company>.env)
#   SERVER_ENV_FILE    the deploy/server env file, holding PostgresL's POSTGRES_PASSWORD (default: deploy/server/.env)
#   SOURCE_HOST        the source server on geoassets_default                  (default: postgres)
#   JOBS               pg_dump/pg_restore parallel jobs                          (default: 4)
#
# Refuses to run when the target database already exists. Prints no secret.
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
server_env_file="${SERVER_ENV_FILE:-$repo_root/deploy/server/.env}"
source_host="${SOURCE_HOST:-postgres}"
jobs="${JOBS:-4}"
[[ "$jobs" =~ ^[1-9][0-9]?$ ]] || { echo "JOBS must be a number from 1 to 99." >&2; exit 1; }
target_container="geoasset-postgres-${company}"
database="geoassets_${company}"
dump_dir="/var/lib/postgresql/backups/move-${database}"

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

[[ ",$(env_value "$silo_env_file" COMPOSE_PROFILES | tr -d ' ')," == *,own-postgres,* ]] \
  || { echo "$silo_env_file does not ask for its own Postgres (COMPOSE_PROFILES=own-postgres)." >&2; exit 2; }
[[ "$(docker inspect -f '{{.State.Running}}' "$target_container" 2>/dev/null || true)" == "true" ]] \
  || { echo "$target_container is not running: docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file $silo_env_file up -d silo-postgres" >&2; exit 2; }

# The source's password, passed into the container by name (SOURCE_PGPASSWORD) and never on a command line.
SOURCE_PGPASSWORD="$(env_value "$server_env_file" POSTGRES_PASSWORD)"
[[ -n "$SOURCE_PGPASSWORD" ]] || { echo "POSTGRES_PASSWORD is empty or missing in $server_env_file." >&2; exit 2; }
export SOURCE_PGPASSWORD

in_target() {
  docker exec -u postgres -e SOURCE_PGPASSWORD -e PGAPPNAME=geoassets-move-database "$target_container" "$@"
}

# The same, reading this script's stdin.
in_target_stdin() {
  docker exec -i -u postgres -e PGAPPNAME=geoassets-move-database "$target_container" "$@"
}

until in_target pg_isready -q; do sleep 1; done

if [[ "$(in_target psql -tAc "SELECT 1 FROM pg_database WHERE datname = '${database}'")" == "1" ]]; then
  echo "${database} already exists in ${target_container}: refusing to overwrite it." >&2
  exit 2
fi

started=$(date +%s)
echo "Roles: copying the source's roles other than postgres (the target keeps its own postgres password; a role it already has is reported and kept)…"
in_target sh -c "PGPASSWORD=\"\$SOURCE_PGPASSWORD\" pg_dumpall -h '${source_host}' -U postgres --roles-only" \
  | grep -Ev '^(CREATE|ALTER) ROLE postgres( |;)' \
  | in_target_stdin psql -q -v ON_ERROR_STOP=0 -d postgres >/dev/null

echo "Dump: ${database} from ${source_host} into ${dump_dir} (${jobs} jobs)…"
in_target rm -rf "$dump_dir"
in_target sh -c "PGPASSWORD=\"\$SOURCE_PGPASSWORD\" pg_dump -h '${source_host}' -U postgres -Fd -j ${jobs} -f '${dump_dir}' '${database}'"
dumped=$(date +%s)
echo "Dump: done in $((dumped - started)) s, $(in_target du -sh "$dump_dir" | cut -f1)."

echo "Restore: ${database} in ${target_container} (${jobs} jobs)…"
in_target createdb -T template0 "$database"
in_target pg_restore -d "$database" -j "$jobs" --exit-on-error "$dump_dir"
in_target psql -q -d "$database" -c 'ANALYZE'
restored=$(date +%s)
echo "Restore: done in $((restored - dumped)) s."

for table in geo_entity geo_entity_attribute '"__EFMigrationsHistory"'; do
  source_rows="$(in_target sh -c "PGPASSWORD=\"\$SOURCE_PGPASSWORD\" psql -h '${source_host}' -U postgres -d '${database}' -tAc 'SELECT count(*) FROM ${table}'")"
  target_rows="$(in_target psql -d "$database" -tAc "SELECT count(*) FROM ${table}")"
  echo "Check ${table}: source ${source_rows}, target ${target_rows}."
  [[ "$source_rows" == "$target_rows" ]] || { echo "Row counts differ for ${table}." >&2; exit 3; }
done

in_target rm -rf "$dump_dir"
echo "Done in $((restored - started)) s: ${database} is in ${target_container}; the source database is unchanged."
echo "Next: deploy/distributor-silo/provision-database.sh ${company}, then recreate the silo (README.md \"Own Postgres\")."
