#!/usr/bin/env bash
# Backups and point-in-time restore of a company silo's own Postgres container (XD01-552; the own layout only — README.md
# "Own Postgres", runbook docs/runbooks/silo-backup-restore.md). The container archives every WAL segment into the
# wal-archive volume (archive_command, archive_timeout 60 s); this script adds the base backups a restore starts from, and
# the restore itself into a fresh container. It reads and writes only Docker volumes of the company's Compose project
# (geoassets-silo-<company>_…), so a restore works with the original container stopped or gone.
#
# Usage, from anywhere:
#   backup-database.sh base    <company>                 a base backup (pg_basebackup, tar + gzip, WAL streamed) into
#                                                         the backups volume: base-<UTC stamp>/
#   backup-database.sh dump    <company>                 a logical dump (pg_dump -Fc) of geoassets_<company>:
#                                                         dump-<UTC stamp>.dump
#   backup-database.sh list    <company>                 the backups, and the WAL archive's size and newest segment
#   backup-database.sh prune-wal <company>               removes the archived WAL older than the oldest base backup
#                                                         left in the backups volume (pg_archivecleanup); delete old
#                                                         base-<stamp>/ directories first to prune further
#   backup-database.sh restore <company> '<time>'        a point-in-time restore to <time> (any form GNU date reads; give
#                                                         the zone, e.g. '2026-12-04 01:23:45+00') from the newest base
#                                                         backup taken before it, into the new container
#                                                         geoasset-postgres-<company>-restore (volume
#                                                         geoassets-silo-<company>_restore-data) on geoassets_default
#   backup-database.sh discard-restore <company>         removes that container and its volume
#
# Then point the silo at the restored server: POSTGRES_HOST=geoasset-postgres-<company>-restore in the env file and
# recreate kernel-silo (the runbook). The restored server archives nothing (archive_mode=off): its new timeline never
# mixes into the original's archive.
#
# Environment (optional): POSTGRES_IMAGE, the image of the one-shot and restore containers (linux/amd64; default: the pinned PostGIS
# image of docker-compose.yaml's silo-postgres — keep the two in sync).
set -euo pipefail

usage() {
  sed -n '7,23p' "$0" | sed 's/^# \{0,1\}//' >&2
  exit 1
}

[[ $# -ge 2 ]] || usage
command="$1"
company="$2"
[[ "$company" =~ ^[a-z][a-z0-9_]{0,39}$ ]] || usage

image="${POSTGRES_IMAGE:-postgis/postgis:16-3.5@sha256:94146ac37bc61e2322f88016056c5920729cb8c64c8542ed590af8fc2abdac07}"
project="geoassets-silo-${company}"
container="geoasset-postgres-${company}"
database="geoassets_${company}"
backups_volume="${project}_backups"
archive_volume="${project}_wal-archive"
restore_container="${container}-restore"
restore_volume="${project}_restore-data"

require_volume() {
  docker volume inspect "$1" >/dev/null 2>&1 || { echo "Volume $1 does not exist: is ${company} on its own Postgres?" >&2; exit 2; }
}

require_running() {
  [[ "$(docker inspect -f '{{.State.Running}}' "$container" 2>/dev/null || true)" == "true" ]] \
    || { echo "$container is not running." >&2; exit 2; }
}

# A one-shot shell in the image, with the backups (read-write) and WAL archive (read-only) volumes mounted.
with_volumes() {
  docker run --rm --platform linux/amd64 -v "${backups_volume}:/backups" -v "${archive_volume}:/wal-archive:ro" "$@"
}

case "$command" in
  base)
    [[ $# -eq 2 ]] || usage
    require_running
    stamp="$(date -u +%Y%m%dT%H%M%SZ)"
    started=$(date +%s)
    echo "Base backup of ${container} into base-${stamp}/…"
    docker exec -u postgres -e PGAPPNAME=geoassets-backup "$container" pg_basebackup -D "/var/lib/postgresql/backups/base-${stamp}" \
      -Ft -z -X stream -c fast -l "base-${stamp}"
    echo "Done in $(( $(date +%s) - started )) s: $(docker exec "$container" du -sh "/var/lib/postgresql/backups/base-${stamp}" | cut -f1)."
    ;;

  dump)
    [[ $# -eq 2 ]] || usage
    require_running
    stamp="$(date -u +%Y%m%dT%H%M%SZ)"
    started=$(date +%s)
    echo "Logical dump of ${database} into dump-${stamp}.dump…"
    docker exec -u postgres -e PGAPPNAME=geoassets-backup "$container" pg_dump -Fc -f "/var/lib/postgresql/backups/dump-${stamp}.dump" "$database"
    echo "Done in $(( $(date +%s) - started )) s: $(docker exec "$container" du -sh "/var/lib/postgresql/backups/dump-${stamp}.dump" | cut -f1)."
    echo "Restore it into an empty database with: pg_restore -d <database> -j 4 dump-${stamp}.dump"
    ;;

  list)
    [[ $# -eq 2 ]] || usage
    require_volume "$backups_volume"
    require_volume "$archive_volume"
    with_volumes "$image" sh -c '
      echo "Backups (${0}):"; cd /backups && du -sh -- * 2>/dev/null || echo "  none"
      echo "WAL archive (${1}): $(du -sh /wal-archive | cut -f1), $(ls /wal-archive | wc -l) file(s), newest $(ls /wal-archive | sort | tail -n 1)"
    ' "$backups_volume" "$archive_volume"
    ;;

  prune-wal)
    [[ $# -eq 2 ]] || usage
    require_volume "$backups_volume"
    require_volume "$archive_volume"
    # The oldest base backup's first WAL segment, from the backup_label in its base.tar.gz; every archived segment before
    # it is needed by no restore this volume can start.
    docker run --rm --platform linux/amd64 -u postgres -v "${backups_volume}:/backups:ro" -v "${archive_volume}:/wal-archive" \
      "$image" sh -c '
      set -e
      oldest="$(ls -d /backups/base-* 2>/dev/null | sort | head -n 1)"
      [ -n "$oldest" ] || { echo "No base backup: nothing can be pruned." >&2; exit 1; }
      first="$(tar -xzOf "$oldest/base.tar.gz" backup_label | sed -n "s/^START WAL LOCATION: .*(file \([0-9A-F]*\))$/\1/p")"
      [ -n "$first" ] || { echo "No START WAL LOCATION in $oldest/base.tar.gz." >&2; exit 1; }
      before="$(ls /wal-archive | wc -l)"
      pg_archivecleanup /wal-archive "$first"
      echo "Kept the WAL from $first (oldest base backup ${oldest#/backups/}): $before file(s) before, $(ls /wal-archive | wc -l) now, $(du -sh /wal-archive | cut -f1)."
    '
    ;;

  restore)
    [[ $# -eq 3 ]] || usage
    target="$3"
    require_volume "$backups_volume"
    require_volume "$archive_volume"
    if docker inspect "$restore_container" >/dev/null 2>&1 || docker volume inspect "$restore_volume" >/dev/null 2>&1; then
      echo "${restore_container} or ${restore_volume} already exists: backup-database.sh discard-restore ${company} first." >&2
      exit 2
    fi
    started=$(date +%s)
    # The newest base backup that started before the target (base-<stamp> names its start in UTC), and the target in the
    # form recovery_target_time takes — both decided by GNU date in the image, never the host's date.
    choice="$(with_volumes -e TARGET="$target" "$image" sh -c '
      set -e
      target_epoch="$(date -u -d "$TARGET" +%s)" || { echo "unreadable time" >&2; exit 1; }
      best=""
      for dir in /backups/base-*; do
        [ -f "$dir/base.tar.gz" ] || continue
        stamp="${dir#/backups/base-}"
        epoch="$(date -u -d "$(echo "$stamp" | sed -E "s/^(....)(..)(..)T(..)(..)(..)Z$/\1-\2-\3 \4:\5:\6 UTC/")" +%s)"
        [ "$epoch" -lt "$target_epoch" ] && best="${dir#/backups/}"
      done
      [ -n "$best" ] || { echo "no base backup started before the target" >&2; exit 1; }
      printf "%s|%s\n" "$best" "$(date -u -d "$TARGET" "+%Y-%m-%d %H:%M:%S.%6N+00")"
    ')"
    base="${choice%%|*}"
    target_utc="${choice#*|}"
    echo "Restore to ${target_utc} from ${base} into ${restore_container}…"

    docker volume create --label "geoassets.silo.company=${company}" "$restore_volume" >/dev/null
    with_volumes -v "${restore_volume}:/var/lib/postgresql/data" -e BASE="$base" -e TARGET_UTC="$target_utc" "$image" sh -c '
      set -e
      data=/var/lib/postgresql/data
      tar -xzf "/backups/$BASE/base.tar.gz" -C "$data"
      mkdir -p "$data/pg_wal"
      tar -xzf "/backups/$BASE/pg_wal.tar.gz" -C "$data/pg_wal"
      touch "$data/recovery.signal"
      {
        echo "restore_command = '"'"'cp /var/lib/postgresql/wal-archive/%f %p'"'"'"
        echo "recovery_target_time = '"'"'$TARGET_UTC'"'"'"
        echo "recovery_target_action = '"'"'promote'"'"'"
      } >> "$data/postgresql.auto.conf"
      chown -R postgres:postgres "$data"
      chmod 700 "$data"
    '
    extracted=$(date +%s)

    docker run -d --platform linux/amd64 --name "$restore_container" --network geoassets_default \
      --label "geoassets.silo.company=${company}" --label "geoassets.silo.restore-target=${target_utc}" \
      -v "${restore_volume}:/var/lib/postgresql/data" -v "${archive_volume}:/var/lib/postgresql/wal-archive:ro" \
      "$image" postgres -c archive_mode=off >/dev/null

    # Recovery replays the archive up to the target, then promotes: done when the server accepts connections and is no
    # longer in recovery. A target past the newest archived WAL makes recovery fail and the container stop.
    until [[ "$(docker exec -u postgres "$restore_container" psql -tAc 'SELECT pg_is_in_recovery()' 2>/dev/null || true)" == "f" ]]; do
      if [[ "$(docker inspect -f '{{.State.Running}}' "$restore_container")" != "true" ]]; then
        docker logs --tail 30 "$restore_container" >&2
        echo "Recovery failed: ${restore_container} stopped (logs above). Remove it with discard-restore." >&2
        exit 3
      fi
      sleep 2
    done
    finished=$(date +%s)
    docker logs "$restore_container" 2>&1 | grep -E 'recovery stopping|last completed transaction|selected new timeline' || true
    echo "Restored in $((finished - started)) s (extract $((extracted - started)) s, replay and promote $((finished - extracted)) s)."
    echo "Point the silo at it: POSTGRES_HOST=${restore_container} in the env file, then recreate kernel-silo."
    ;;

  discard-restore)
    [[ $# -eq 2 ]] || usage
    docker rm -f "$restore_container" >/dev/null 2>&1 || true
    docker volume rm "$restore_volume" >/dev/null 2>&1 || true
    echo "Removed ${restore_container} and ${restore_volume} (when they existed)."
    ;;

  *)
    usage
    ;;
esac
