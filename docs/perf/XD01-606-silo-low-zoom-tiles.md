# XD01-606 — COELBA's low-zoom silo tiles: an aggregate cell rollup

**Finding:** F8 of the pilot rehearsal ([`docs/security/XD01-558-pilot-rehearsal.md`](../security/XD01-558-pilot-rehearsal.md)).
After a write advanced COELBA's tile version `{v}`, its tiles at zooms 7–12 took about 30 s, were cancelled, and the map
stayed empty.

**Budget, stated here as the ticket asks.** After a write that advances the silo's `{v}`, the map at regional zooms 6–12
over Salvador draws within **2 s**: every tile of a 4 × 3 viewport answered, cold, through the gateway.
**Measured: at most 0.82 s.**

## The cause

Below each type's `VectorFromZoom` (`coelba.tiles.env`, from the XD01-485 calibration), COELBA's dense types are drawn
as aggregates: a 64 × 64 grid of counted points per tile. `PostgresVectorTileSource` counted them live from
`geo_entity`. At low zooms one tile covers hundreds of thousands of features.

The Salvador z7 tile (`7/50/68`) read **889,158 rows** through `IX_geo_entity_geom_3857_centroid`, with 142,697 heap
blocks read. It then sorted them with an 86 MB external sort to group them into 3,041 cells. Timings are from `psql`
against COELBA's own Postgres, as tuned by XD01-605:

| Tile | First read | Again |
|---|---|---|
| z7 `50/68` | **30.3 s** | 9.5 s |
| z9 `201/274` | 7.0 s | — |
| z10 `402/549` | 2.9 s | — |
| z12 `1610/2196` | 1.4 s | — |

30 s is `PostgresVectorTileSource.QueryTimeout`. So a cold z7 tile was cancelled and never cached, and the next request
started it again. Any write evicts the tiles that cover it at every cached zoom, so after a write every low-zoom tile
was cold again.

## The fix

Aggregates up to zoom 12 (`CellRollupMaxZoom`) are read from a rollup, kept per organization, asset type and cell:

- **`geo_entity_tile_cell`:** a cell of level zoom + 6 (levels 6–18) holds its features' count and the sums of their
  centroid coordinates. A tile reads its at most 4,096 cells per layer by key: organization, type, level and the
  tile's own column and row.
- **`geo_entity_tile_cell_change`:** statement-level triggers on `geo_entity` append each committed write's centroids
  as +1/−1 rows. Insert, update and delete use transition tables, and truncate empties the rollup. An edit that keeps
  a feature's organization, type and centroid adds nothing. The table is append-only, so concurrent writers never
  wait on a shared cell.
- **Reads and compaction:** a tile adds the pending changes to the cells it reads, so the rollup is exact at every
  moment. `PostgresTileCellCompaction` folds them into the cells in batches of 50,000; the `postgres-spatial` module's
  `TileCellCompactor` runs it every 5 s, one replica at a time.
- **Scope-limited grants:** a grant's features are counted from their `scopeId` rows, through the trigram index on
  `geo_entity_attribute`.
- **Above zoom 12:** tiles still count `geo_entity` live. A tile there is small.

The points are the same: the count is exact, and the position is the mean of the centroids. The tiles' bytes matched
the live path's at z7, z9 and z12 (247,824, 319,177 and 397,062 bytes). The z10 tile differed by 83 bytes of
floating-point position. The provider tests compare the rollup with the live count, pending and folded, at zooms 3, 7,
10 and 12, after moves, deletes and edits.

## Measured after

Host: as in XD01-605. Apple Silicon, Docker Desktop with 8 vCPU and 16 GB, every local stack running. COELBA's
Postgres image is amd64-only and runs emulated. Load average was about 17–22 throughout.

### The migration on COELBA (4.96 M rows, 4,179,842 with a centroid)

The silo was stopped, and the migration was applied by hand as in
[`geo-entity-table-rewrites.md`](../runbooks/geo-entity-table-rewrites.md) with `max_parallel_workers_per_gather = 0`.

| Step | Time |
|---|---|
| Tables, functions, triggers | < 0.1 s |
| Level 18 from `geo_entity` | 75.2 s |
| Levels 17–6, each from the level below | 24.4 s |
| **Whole migration** | **1 min 40 s** |

The rollup holds 3,633,230 cells in 924 MB. Each of the 13 levels counts all 4,179,842 features.

A first version computed all 13 levels from `geo_entity` in one statement, about 64 M grouped rows. It had not
finished after 9.5 min, when its client was killed and its transaction rolled back. That is why the shipped migration
reads `geo_entity` once.

### The tile SQL (`psql`, the same tiles)

| Tile | Before, first / again | After, first / again |
|---|---|---|
| z6 `25/34` | not measured (> z7) | 3.5 s / 1.4 s |
| z7 `50/68` | 30.3 s / 9.5 s | 0.88 s / **0.49 s** |
| z9 `201/274` | 7.0 s | 0.87 s / **0.62 s** |
| z10 `402/549` | 2.9 s | 1.3 s / **0.48 s** |
| z12 `1610/2196` | 1.4 s | 12.3 s / 2.0 s |

The aggregate part of the z6 tile is now an index scan of 1,565 cells taking about 8 ms. What remains is the discrete
layers': small types with no LOD threshold, found through `IX_geo_entity_geom_3857` (1.3 M index entries at z6, about
0.3 s), and at z12 the vector-tier types. The "first" column came right after the migration had evicted the buffer
cache.

### Through the gateway, as the map reads them

COELBA member token, `/silos/coelba.local/tiles/…`. The viewport is the 4 × 3 tiles around Salvador at each zoom, six
requests at a time as a browser makes them. The silo had been restarted, so its tile cache was empty. Then:

1. "Cold" and "warm": the viewport read twice.
2. One COELBA pole written back unchanged (`PUT`, 204). This advanced `{v}` from `…40.14` to `…40.15` and evicted the
   tiles covering it at every zoom.
3. "After the write": the viewport read again.

| Zoom | Cold: all 12 drawn in | Warm | **After the write** |
|---|---|---|---|
| 6 | 3.40 s | 0.13 s | **0.47 s** |
| 7 | 0.85 s | 0.09 s | **0.22 s** |
| 8 | 0.41 s | 0.24 s | **0.27 s** |
| 9 | 0.32 s | 0.09 s | **0.33 s** |
| 10 | 0.47 s | 0.03 s | **0.23 s** |
| 11 | 7.48 s | 0.04 s | **0.82 s** |
| 12 | 1.30 s | 0.04 s | **0.39 s** |

Every answer was 200 or 204. Before the fix, the same moment ended in about 30 s and 499/500.

The two slow cold figures, z6 and z11, are the first reads after the restart. The database's buffers held none of
those tiles' discrete layers (at z11, `fd2237c0-…`'s 375,753 features become vector), so this is the emulated disk.
After the write, the same tiles were drawn again from Postgres in under a second.

### Gate 4's member profile, again (15:44 UTC)

`scripts/perf-pilot-coelba.sh member`, the profile XD01-605 realigned to the map:

| Class | Measured | p95 | p99 | max | Budget p95 / p99 |
|---|---|---|---|---|---|
| `tiles` | 1,801 | **66.5 ms** | 140 ms | 316 ms | 50 / 200 ms |
| `byid` | 181 | 27.8 ms | 53 ms | 85 ms | 75 / 250 ms |
| `style` | 60 | 14.5 ms | 31 ms | 31 ms | 75 / 250 ms |
| `metadata` | 60 | 19.1 ms | 49 ms | 84 ms | 75 / 250 ms |

2,241 requests, 0 failed, 1 dropped iteration, 0 `429`.

The tiles' p95 is the same as XD01-605's (66 ms), and their max fell from 1.62 s to 316 ms. The profile draws zooms
12–16, where COELBA's dense types are vector features, not aggregates (`VectorFromZoom` 10–15), so the rollup doesn't
reach them. **That p95 is not this ticket's low-zoom cost.** It is the discrete tiles' first draw on the emulated
database. Gate 4 remained open on it until XD01-607 cut those tiles' draw: tiles p95 24 ms
([`XD01-607-gate4-vector-tile-p95.md`](XD01-607-gate4-vector-tile-p95.md)).

## What it costs

- **Disk.** COELBA has 3.6 M cells in 924 MB for 4.2 M features (`geo_entity`: 5.3 GB).
- **Writes.** Each statement on `geo_entity` appends one change row per feature whose centroid it adds or removes;
  updates that move nothing add none. The compactor turns each change into 13 cell upserts, in batches of 50,000, off
  the writer's path.
- **The migration.** It creates the triggers and then backfills, all in one transaction. Writes to `geo_entity` wait
  for it (`SHARE ROW EXCLUSIVE`); reads don't. On a populated database, apply it by hand before rolling the image:
  [`geo-entity-table-rewrites.md`](../runbooks/geo-entity-table-rewrites.md). It is listed in `table-rewrites.txt`.

## Noted on this host, not caused by the change

From 14:09 to 15:02 UTC, COELBA's emulated Postgres restarted itself 13 times. Each time a server process exited with
code 2, with no error logged first; one of them followed the killing of the first migration attempt's client. This began before the migration was first attempted, while the host's load average
was about 17–22 from parallel test runs. No restart happened during any measurement above, all taken after 15:05.
