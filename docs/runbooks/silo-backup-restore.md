# Runbook: back up and restore a company silo's database (XD01-552)

A company silo (`deploy/distributor-silo`, one `GeoAssets.Server` kernel per distribution company) keeps all of the
company's data in one database, `geoassets_<company>`: the network (`geo_entity`, `geo_entity_attribute`), its
organizations and grants, the target ledger, and the occupancy that approved NeutralOperator orders write back to its
poles. This runbook covers backing that database up and restoring it to a point in time.

- **Locally**, with the silo on its own Postgres container: the procedure below, rehearsed by the drill at the end.
- **In Azure**, with the silo on its own Azure Database for PostgreSQL Flexible Server: [Azure](#azure-flexible-server),
  written only. It is proven at go-live (XD01-217).

## What is backed up, and how

| | Local (`geoasset-postgres-<company>`) | Azure (Flexible Server) |
|---|---|---|
| Continuous | Every WAL segment copied into the `geoassets-silo-<company>_wal-archive` volume (`archive_command`); a quiet server still closes a segment every 60 s (`archive_timeout`) | Built in: WAL shipped to geo-redundant storage |
| Full | `backup-database.sh base <company>`: `pg_basebackup` (tar, gzip, WAL streamed) into the `…_backups` volume | Built in: daily snapshots |
| Logical | `backup-database.sh dump <company>`: `pg_dump -Fc` into `…_backups` | `pg_dump` from a jump host, when a portable copy is needed |
| Point in time | Any moment after the oldest base backup, up to the newest archived WAL | Any moment in the retention window (14 days for the pilot) |
| Restores into | A new container, `geoasset-postgres-<company>-restore`, on a new volume | A new server |

The scripts are in `deploy/distributor-silo/`; [the silo README](../../deploy/distributor-silo/README.md#own-postgres-xd01-552)
covers the layout. A silo in the shared deploy/server Postgres (`PostgresL`) has no WAL archive: back it up with
`pg_dump` only, or move it to its own container first (`move-database.sh`).

**Locally, every backup is on the same Docker VM as the database.** It survives a dropped table, a bad migration or a
bad write, not the loss of the VM's disk. Copy `…_backups` and `…_wal-archive` elsewhere if that matters
(`docker run --rm -v geoassets-silo-coelba_backups:/b -v "$PWD":/out alpine tar czf /out/backups.tgz -C /b .`).

## Routine

```bash
SILO="docker compose -f deploy/distributor-silo/docker-compose.yaml --env-file deploy/distributor-silo/coelba.env"
deploy/distributor-silo/backup-database.sh base coelba    # after the move, then e.g. weekly: replay time grows with the WAL since the last one
deploy/distributor-silo/backup-database.sh list coelba    # backups, archive size, newest archived segment
```

Pruning: a base backup is needed only while it is the newest one before a moment you may want to restore to. Delete
older `base-<stamp>/` directories from the backups volume by hand, then `backup-database.sh prune-wal coelba` removes
every archived WAL segment before the oldest base backup left (`pg_archivecleanup`, from that backup's `backup_label`).
Run it once after a move: the move's bulk load archives about as much WAL as the database's size, none of it needed
once the first base backup exists.

## Restore to a point in time

1. **Pick the moment.** A time with its zone, just before the damage (e.g. the last good write in the silo's logs, or
   the time a bad change was made, minus a second). It must be after the oldest base backup and before the newest
   archived WAL: `backup-database.sh list` shows both. If the original server still runs and the moment is within the
   last minute, close the current segment first:
   `docker exec -u postgres geoasset-postgres-coelba psql -c 'SELECT pg_switch_wal()'`.
2. **Restore into a fresh container.** The original stays as it is (stopped or not), so you can compare or go back:

   ```bash
   deploy/distributor-silo/backup-database.sh restore coelba '2026-12-04 10:32:00+00'
   ```

   It takes the newest base backup that started before the moment, extracts it into the volume
   `geoassets-silo-coelba_restore-data`, and starts `geoasset-postgres-coelba-restore` on `geoassets_default` with
   `recovery_target_time` set and `archive_mode=off`. Postgres replays the archive up to the moment, stops before the
   first transaction that committed after it, and promotes (a new timeline). The script prints the recovery's own log
   lines (`recovery stopping before commit of transaction …`, `last completed transaction was at log time …`) and the
   timings. A moment past the newest archived WAL fails (`recovery ended before configured recovery target was
   reached`): pick an earlier one, `discard-restore`, and run it again.
3. **Check it** before pointing anything at it, e.g.:

   ```bash
   docker exec -u postgres geoasset-postgres-coelba-restore psql -d geoassets_coelba -c 'SELECT count(*) FROM geo_entity'
   ```

4. **Point the silo at it.** In `deploy/distributor-silo/coelba.env`, `POSTGRES_HOST=geoasset-postgres-coelba-restore`,
   then `$SILO up -d --no-build kernel-silo`. The silo answers from the restored data at once; its tiles carry the
   restored database's `{v}`.
5. **Afterwards**, one of:
   - **Keep the restore.** It has no WAL archiving and is not the project's `silo-postgres`. Make it the primary
     again: `$SILO stop kernel-silo`, then `move-database.sh`'s approach the other way — with the original's database
     renamed or dropped, `pg_dump` the restore and `pg_restore` it into `geoasset-postgres-coelba` — set
     `POSTGRES_HOST=geoasset-postgres-coelba` back, `$SILO up -d --no-build kernel-silo`, take a new base backup
     (the old ones are on the previous timeline's data), and `discard-restore`.
   - **Discard it** (a drill, or the original was fine): `POSTGRES_HOST=geoasset-postgres-coelba` back,
     `$SILO up -d --no-build kernel-silo`, `backup-database.sh discard-restore coelba`.

**What a restore rewinds, and what it doesn't.** Only the silo's database. Everything that happened in other services
after the moment stays: NeutralOperator.Server's orders, sagas and occupancy rows, the shared kernel's database, the
broker's delivered messages, and tile caches keyed by an older `{v}`. After a real restore:

- An order approved after the moment is `Approved` in NeutralOperator.Server, but its write-back is gone from the silo.
  Re-apply it (the saga's retry, `POST /api/workflow/service-orders/{id}/occupancy-saga/retry`, re-stages the same batch;
  the silo has also lost the batch's idempotency record, so it applies it again) or reconcile by hand.
- Reservations on the silo's target ledger made after the moment are gone; the orders that hold them don't know.
  List them from NeutralOperator.Server's targets and re-reserve or cancel.
- The kernel registry and grants of the silo's own identity database rewind too: a grant made after the moment must be
  made again.

## Azure: Flexible Server

Written only; proven at go-live (XD01-217). The silo's server is an Azure Database for PostgreSQL Flexible Server of its
own with 14 days of backup retention, provisioned by the pilot's Azure Terraform (XD01-556, `deploy/terraform/azure`,
module `silo`: server `psql-<prefix>-<env>-<company>` in resource group `rg-<prefix>-<env>-silo-<company>`).

1. **Restore to a new server** (a point-in-time restore never overwrites the source):

   ```bash
   az postgres flexible-server restore \
     --resource-group <rg> --name <company>-pg-restore-<yyyymmddhhmm> \
     --source-server <company>-pg --restore-time '2026-12-04T10:32:00Z'
   ```

   It inherits the source's SKU, version, storage and admin login, and its networking unless
   `--subnet`/`--private-dns-zone` say otherwise. Re-apply what a restore does not copy, with the same Terraform pointed
   at the new name: firewall rules or private endpoint, Entra admin, diagnostic settings, and any server parameter
   that differs from the defaults the restore keeps (check `az postgres flexible-server parameter list` on both).
2. **Check it** from a host on the VNet (`psql "host=<new>.postgres.database.azure.com dbname=geoassets_<company> …"`).
3. **Repoint the silo**: its `ConnectionStrings__GeoAssets` (the secret its deployment reads — the per-silo chart is
   XD01-553) to the new host, then restart the silo's pods. The silo needs no other change.
4. **Afterwards**: keep the new server as the primary (point the Terraform at it; delete the old server only when no
   longer needed — its automatic backups go with it) or delete the restore. The "what a restore rewinds" list above
   applies unchanged.

## The shared kernel's database

The same procedure applies unchanged to the shared kernel's database once it is on a server of its own (in Azure it
is: one Flexible Server, the same `az postgres flexible-server restore`). Locally it is in `PostgresL`, which has no WAL
archiving, so only `pg_dump` applies there. Its rewind list is longer: every organization's catalog, identity, grants,
the order-type registry and the kernel's target ledger.

## Drill

Run on 2026-12-04 on the local stack, Docker Desktop on Apple Silicon. The PostGIS image is amd64-only, so every
Postgres here runs emulated, and real hardware is faster.

**The move.** COELBA's `geoassets_coelba` went from `PostgresL` to `geoasset-postgres-coelba` with `move-database.sh`
(`JOBS=2`).

| Step | Result |
|---|---|
| Size | 4,179,842 `geo_entity` rows and 50,278,602 `geo_entity_attribute` rows; 17 GB in `PostgresL`, 15 GB after the restore |
| Dump | 39 s, 691 MB (`-Fd`, compressed) |
| Restore | 419 s, including the indexes and `ANALYZE` |
| Total | 458 s, plus provisioning and the silo's restart (the silo stays stopped throughout) |
| Check | Row counts equal on both sides (`geo_entity`, `geo_entity_attribute`, 73 migrations); `provision-database.sh` found no pending migration |
| Tiles | The Web app (MapLibre, gateway) drew COELBA's tiles from the new container as before |

The move's bulk load archived about 6.3 GB of WAL. After the first base backup, `prune-wal` cut the archive from 1,237
segments to 6 (81 MB).

**The base backup.** `backup-database.sh base coelba` produced `base-20261204T035915Z`: 2.6 GB compressed, in 226 s.

**The drill.** It ran against the live silo and NeutralOperator.Server, with a member of COELBA as the caller. All
times are UTC.

| When | What |
|---|---|
| 10:26–10:28 | Order `1e2a2640-…` created: shared-use pole work, source `coelba.local`, on COELBA pole `13a2fa1e-…`. The pole had no occupancy in the silo. An occupant was staged at position 2; the order was dispatched, started, completed and approved |
| 10:28:36 | The silo applied the write-back batch: `occupancyClass = Low`, `occupantCount = 2` |
| 10:28:41 | Saga `Committed`, order `Approved` |
| **10:32:00** | **T, the moment to restore to** |
| 10:32:09 | A later change on the same pole, written straight into the silo's database: the name became `Poste 138111 (drill later change)`, `occupancyClass = High`, and `drill.laterChange` was set. Then `pg_switch_wal()` |
| 10:33 | `backup-database.sh restore coelba '2026-12-04 10:32:00+00'` |

The restore took **193 s**: 113 s to extract the base backup, 80 s to replay about 6.5 h of WAL and promote. Postgres
logged:

- `recovery stopping before commit of transaction 1614, time 2026-12-04 10:32:10.02`
- `last completed transaction was at log time 2026-12-04 10:28:43.69`
- `selected new timeline ID: 2`

| Pole `13a2fa1e-…` | Restored | Original, after the later change |
|---|---|---|
| Name | `Poste 138111` | `Poste 138111 (drill later change)` |
| `occupancyClass` | `Low` (the approval's write-back) | `High` |
| `occupantCount` | `2` | `2` |
| `drill.laterChange` | absent | `XD01-552` |
| `geo_entity` rows | 4,179,842 | 4,179,842 |

**Pointing the silo at the restore.** `POSTGRES_HOST=geoasset-postgres-coelba-restore` was set, and `kernel-silo` was
recreated. It was healthy within 5 s, and the Web app drew the pole from the restored data: the occupied style,
`Poste 138111`. The silo was then pointed back at `geoasset-postgres-coelba`, `discard-restore` was run, and the later
change was undone by hand.

**Result: pass.** The approval's occupancy is in the restore, and the later change is not.
