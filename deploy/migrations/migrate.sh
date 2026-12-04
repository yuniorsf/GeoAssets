#!/usr/bin/env bash
# XD01-554: applies one EF Core migration chain of the migration image (deploy/migrations/Dockerfile) to the database of
# GEOASSETS_MIGRATIONS_CONNECTION — the entrypoint of the Helm charts' pre-install/pre-upgrade migration Jobs, one Job
# per chain, in order (deploy/helm/README.md "Database migrations").
#
#   geoassets-migrate <chain>          e.g. kernel-geoassets; `geoassets-migrate --list` names the image's chains
#
# 1. Waits for the server (pg_isready, GEOASSETS_MIGRATIONS_WAIT_SECONDS, default 120).
# 2. The table-rewrite guard (XD01-467): when the chain has a table-rewrites.txt ("<migration id> <table>" lines, kept
#    next to its migrations), a listed migration that is not in the chain's history while its table holds data stops the
#    run before anything is applied — exit 3, naming docs/runbooks/geo-entity-table-rewrites.md — unless its id is in
#    GEOASSETS_MIGRATIONS_ALLOW_TABLE_REWRITES (the window the runbook describes, decided by an operator). A database or
#    table that does not exist yet, or an empty table, is no rewrite: applied like any other migration.
# 3. Runs the chain's bundle (`efbundle --connection`), which applies every pending migration, each in its own
#    transaction, and creates the database first when it does not exist (EF Core; needs CREATEDB, else create it first).
#
# Environment:
#   GEOASSETS_MIGRATIONS_CONNECTION       the Npgsql connection string, from the release's Secret (required; never logged).
#                                         Values must not be quoted (no ' or "): the guard reads it as key=value pairs.
#   GEOASSETS_MIGRATIONS_COMMAND_TIMEOUT  seconds one migration batch may run, replacing the string's Command Timeout
#                                         (default 1800; 0 = no limit). Npgsql's 30 s default fails a rewrite on a large
#                                         table — the reason the kernel's startup must not apply one.
#   GEOASSETS_MIGRATIONS_LOCK_TIMEOUT     PostgreSQL lock_timeout of the bundle's session (e.g. 60s; empty = none): a
#                                         migration that waits longer for a lock fails, instead of queueing every
#                                         request of the running pods behind it.
#   GEOASSETS_MIGRATIONS_ALLOW_TABLE_REWRITES  migration ids (comma or space separated) the guard lets through.
#
# Exit codes: 0 applied (or nothing pending); 1 the bundle failed; 2 usage or configuration; 3 stopped by the
# table-rewrite guard; 4 the database server did not answer.
set -euo pipefail

root=/migrations
runbook=docs/runbooks/geo-entity-table-rewrites.md

log() { printf '[migrate %s] %s\n' "${chain:-?}" "$*"; }
fail() { local code="$1"; shift; printf '[migrate %s] error: %s\n' "${chain:-?}" "$*" >&2; exit "$code"; }

usage() { sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; }
case "${1:-}" in
  --list) find "$root" -mindepth 1 -maxdepth 1 -type d -printf '%f\n' | sort; exit 0 ;;
  -h|--help) usage; exit 0 ;;
  "") usage >&2; exit 2 ;;
esac
chain="$1"
[[ "$chain" =~ ^[a-z0-9-]+$ && -x "$root/$chain/efbundle" ]] || fail 2 "no chain '$chain' in this image (chains: $(find "$root" -mindepth 1 -maxdepth 1 -type d -printf '%f '))"
context="$(sed -n 's/^context=//p' "$root/$chain/chain.conf")"
history_table="$(sed -n 's/^history_table=//p' "$root/$chain/chain.conf")"
[[ -n "$context" && -n "$history_table" ]] || fail 2 "$root/$chain/chain.conf names no context or history table"

connection="${GEOASSETS_MIGRATIONS_CONNECTION:-}"
[[ -n "$connection" ]] || fail 2 "GEOASSETS_MIGRATIONS_CONNECTION is empty: the release's Secret has no connection string"
[[ "$connection" != *\"* && "$connection" != *\'* ]] \
  || fail 2 "the connection string has a quoted value, which this runner does not read: use values without ; ' \""
command_timeout="${GEOASSETS_MIGRATIONS_COMMAND_TIMEOUT:-1800}"
[[ "$command_timeout" =~ ^[0-9]+$ ]] || fail 2 "GEOASSETS_MIGRATIONS_COMMAND_TIMEOUT must be whole seconds (0 = no limit)"
lock_timeout="${GEOASSETS_MIGRATIONS_LOCK_TIMEOUT:-}"
[[ -z "$lock_timeout" || "$lock_timeout" =~ ^[0-9]+(ms|s|min)?$ ]] || fail 2 "GEOASSETS_MIGRATIONS_LOCK_TIMEOUT must be like 60s, 500ms or 2min"
wait_seconds="${GEOASSETS_MIGRATIONS_WAIT_SECONDS:-120}"
[[ "$wait_seconds" =~ ^[0-9]+$ ]] || fail 2 "GEOASSETS_MIGRATIONS_WAIT_SECONDS must be whole seconds"

# The connection string as libpq variables for psql, and rebuilt for the bundle without its own Command Timeout and
# Options (replaced below). Keys as Npgsql reads them: case and spaces ignored, the documented synonyms accepted.
bundle_connection=""
IFS=';' read -r -a pairs <<< "$connection"
for pair in "${pairs[@]}"; do
  [[ "$pair" =~ [^[:space:]] ]] || continue
  [[ "$pair" == *=* ]] || fail 2 "the connection string has a part without '=' (values with ';' are not supported)"
  key="$(printf '%s' "${pair%%=*}" | tr -d '[:space:]' | tr '[:upper:]' '[:lower:]')"
  value="${pair#*=}"
  value="${value#"${value%%[![:space:]]*}"}"
  value="${value%"${value##*[![:space:]]}"}"
  case "$key" in
    host|server) export PGHOST="$value" ;;
    port) export PGPORT="$value" ;;
    database|db) export PGDATABASE="$value" ;;
    username|userid|user|uid) export PGUSER="$value" ;;
    password|pwd|psw) export PGPASSWORD="$value" ;;
    sslmode)
      case "$(printf '%s' "$value" | tr '[:upper:]' '[:lower:]')" in
        disable) export PGSSLMODE=disable ;;
        allow) export PGSSLMODE=allow ;;
        prefer) export PGSSLMODE=prefer ;;
        require) export PGSSLMODE=require ;;
        verifyca) export PGSSLMODE=verify-ca PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt ;;
        verifyfull) export PGSSLMODE=verify-full PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt ;;
        *) fail 2 "unknown SSL Mode in the connection string" ;;
      esac ;;
  esac
  case "$key" in
    commandtimeout|options) ;;
    *) bundle_connection+="$pair;" ;;
  esac
done
[[ -n "${PGHOST:-}" && -n "${PGDATABASE:-}" ]] || fail 2 "the connection string names no Host or no Database"
bundle_connection+="Command Timeout=$command_timeout"
[[ -z "$lock_timeout" ]] || bundle_connection+=";Options=-c lock_timeout=$lock_timeout"
export PGCONNECT_TIMEOUT=10 PGAPPNAME="geoassets-migrate-$chain"

log "$context → database ${PGDATABASE} on ${PGHOST} (command timeout ${command_timeout}s, lock timeout ${lock_timeout:-none})"

# ── 1. The server ──────────────────────────────────────────────────────────────────────────────────────────────────
waited=0
until pg_isready -q >/dev/null 2>&1; do
  if (( waited >= wait_seconds )); then
    fail 4 "the database server ${PGHOST} did not accept connections within ${wait_seconds}s"
  fi
  sleep 2
  waited=$((waited + 2))
done

psql_q() { psql -X -q -t -A -v ON_ERROR_STOP=1 -c "$1"; }

# ── 2. The table-rewrite guard ─────────────────────────────────────────────────────────────────────────────────────
rewrites="$root/$chain/table-rewrites.txt"
if [[ -f "$rewrites" ]]; then
  if ! probe="$(psql_q 'SELECT 1' 2>&1)"; then
    if grep -q 'does not exist' <<< "$probe"; then
      database_exists=false
    else
      fail 4 "cannot query ${PGDATABASE}: $(head -n 1 <<< "$probe")"
    fi
  else
    database_exists=true
  fi
  if [[ "$database_exists" == false ]]; then
    log "guard: database ${PGDATABASE} does not exist yet — nothing to rewrite"
  else
    allowed=" $(printf '%s' "${GEOASSETS_MIGRATIONS_ALLOW_TABLE_REWRITES:-}" | tr ',' ' ') "
    history_exists="$(psql_q "SELECT to_regclass('${history_table//\'/\'\'}') IS NOT NULL")"
    blocked=()
    while read -r id table _; do
      [[ -z "$id" || "$id" == \#* ]] && continue
      [[ "$id" =~ ^[0-9]{14}_[A-Za-z0-9_]+$ && "$table" =~ ^([a-z_][a-z0-9_]*\.)?[a-z_][a-z0-9_]*$ ]] \
        || fail 2 "malformed line in table-rewrites.txt: '$id $table'"
      applied=f
      if [[ "$history_exists" == t ]]; then
        applied="$(psql_q "SELECT EXISTS (SELECT 1 FROM ${history_table} WHERE \"MigrationId\" = '${id}')")"
      fi
      [[ "$applied" == t ]] && continue
      # The heap's size, not a row count: geo_entity has FORCE ROW LEVEL SECURITY, so a non-superuser counts no rows.
      bytes="$(psql_q "SELECT COALESCE(pg_relation_size(to_regclass('${table}')), 0)")"
      if [[ "$bytes" == 0 ]]; then
        log "guard: ${id} is pending, ${table} is empty or absent — no rewrite, applied with the rest"
      elif [[ "$allowed" == *" $id "* ]]; then
        log "guard: ${id} is pending on a populated ${table} (${bytes} bytes) — let through by GEOASSETS_MIGRATIONS_ALLOW_TABLE_REWRITES"
      else
        blocked+=("$id ($table, $bytes bytes)")
      fi
    done < "$rewrites"
    if [[ ${#blocked[@]} -gt 0 ]]; then
      {
        echo "[migrate $chain] STOPPED: pending migration(s) listed as table-rewriting (XD01-467), on a table that holds data:"
        printf '  - %s\n' "${blocked[@]}"
        echo "  Nothing was applied. Each holds ACCESS EXCLUSIVE on its table for the whole rewrite (about a minute per"
        echo "  million rows, more on real data). Apply it by hand in a maintenance window, following the runbook"
        echo "  $runbook, then run the release again: this Job then finds it applied."
        echo "  (Or let it through in that window: migrations.allowTableRewrites=[<migration id>] — the pods keep running"
        echo "  and wait on the lock meanwhile.)"
      } >&2
      exit 3
    fi
  fi
fi

# ── 3. The bundle ──────────────────────────────────────────────────────────────────────────────────────────────────
# The design-time paths read these (GeoAssetsDbContextFactory, NeutralOperatorDbContextFactory, GeoAssets.Server's
# host); --connection then sets the context's connection string.
export ConnectionStrings__GeoAssets="$bundle_connection" ConnectionStrings__NeutralOperator="$bundle_connection"
started=$SECONDS
cd "$root/$chain"
if ! ./efbundle --connection "$bundle_connection"; then
  fail 1 "the bundle failed after $((SECONDS - started))s: migrations committed before the failing one stay applied, the failing one rolled back"
fi
log "done in $((SECONDS - started))s"
