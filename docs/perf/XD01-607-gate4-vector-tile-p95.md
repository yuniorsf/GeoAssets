# XD01-607 — Gate 4: COELBA's vector tiles under the 50 ms p95

**Gate:** XD01-558 gate 4 ([`XD01-558-pilot-rehearsal-perf.md`](XD01-558-pilot-rehearsal-perf.md)) · **Before:**
[`XD01-606-silo-low-zoom-tiles.md`](XD01-606-silo-low-zoom-tiles.md) (tiles p95 66 / 50 ms)

## Result

The member profile of [`tests/perf/pilot-coelba.js`](../../tests/perf/pilot-coelba.js) passes every threshold, on the
local stack: emulated Postgres, the silo's tile cache cold after its restart. Run 2026-12-05 19:09 UTC with
`scripts/perf-pilot-coelba.sh member`. The COELBA silo ran this change; nothing else differed from XD01-606's run.

| Endpoint | Requests | p95 | p99 | max | Budget p95 / p99 |
|---|---|---|---|---|---|
| `tiles` | 1,800 | **24.3 ms** | 47.9 ms | 204 ms | 50 / 200 ms |
| `byid` | 180 | 9.0 ms | 12.7 ms | 73 ms | 75 / 250 ms |
| `style` | 61 | 9.8 ms | 16.3 ms | 19 ms | 75 / 250 ms |
| `metadata` | 61 | 7.9 ms | 41.1 ms | 77 ms | 75 / 250 ms |

2,237 requests, 0 failed, 0 `429`, 4 dropped iterations (≤ 21 allowed), checks 100 %.

That run alone overstates the gain. `byid` doesn't use the tile query, yet its p95 also fell, from 28 ms to 9 ms; this
host varies that much from run to run. The comparison below isolates the change.

## The cause

The profile draws zooms 12–16. Its p95 is the cache misses at zooms 14–16, where COELBA's dense types are discrete
features (`VectorFromZoom` 10–15). In the slowest zoom 15 tile of the sample (6,620 features, 99 ms), the time went to:

| Step | Time |
|---|---|
| Bitmap scan of `geo_entity` | 8 ms |
| The two sorts (per-layer budget, layer order) | ≈ 25 ms, spilled at 4 MB `work_mem`; the silo runs 32 MB |
| **The properties subquery** | **≈ 46 ms** (0.007 ms × 6,620) |
| `ST_AsMVT` | 9 ms |

The properties subquery built each feature's attributes with `jsonb_each_text(custom_attributes)`. That expands all of
a COELBA feature's ≈ 32 attributes, only to keep the few its type's layer rules read and the `?props=` the request asks
for (XD01-512). Most tiles keep none.

## The fix

`PostgresVectorTileSource` now looks up only the wanted keys:

```sql
(SELECT jsonb_object_agg(k.key, d.custom_attributes ->> k.key)
 FROM unnest(coalesce(rk.keys::text[], '{}') || @props) AS k(key)
 WHERE d.custom_attributes ? k.key AND k.key <> ALL(@reserved)) AS attributes
```

The cost follows the wanted keys, not the feature's attributes. The tile is the same:

- `->>` gives the same text as `jsonb_each_text`, and every value is a string (`CustomAttributes` is
  `Dictionary<string, string>`);
- a key asked for twice (a rule's and `?props=`) makes the same object;
- an absent key is left out, as before.

On the 160 sample tiles, both versions returned the same bytes (md5). The 56 vector tile integration tests pass
unchanged.

The direction listed other candidates. With this fix the gate passes, so none was attempted:

- **btree_gist on (`AssetTypeId`, `geom_3857`).** The scan takes 8 of 99 ms.
- **Cache warming.** The profile measures a cold cache, as a new caller scope sees it.
- **Coalescing concurrent draws of one vector tile** (`TileServing.DrawOnceAsync`).

## Native against emulated

The local silo's Postgres (`postgis/postgis:16-3.5`) is amd64-only and runs emulated on Apple Silicon. The comparison
ran on two throwaway containers holding COELBA's schema and its Salvador features (360,423 rows): one native
(`imresamu/postgis:16-3.4`, arm64) and one emulated (`postgis/postgis:16-3.5`).

The sample was 160 random tiles over the profile's area and zooms, seed 607: 6 at z12, 12 at z13, 42 at z14, 50 at
z15 and 50 at z16. Each version ran twice, one session per container, at the silo's `work_mem` (32 MB). The table is
the second pass, plans warm, as on the silo's pooled connections. The draw is in Postgres only (no HTTP, no cache):

| Zoom | Native, before | Native, after | Emulated, before | Emulated, after |
|---|---|---|---|---|
| 14 (p50 / p95) | 23.8 / 58.6 ms | 18.4 / 43.0 ms | 41.2 / 83.9 ms | 31.8 / 66.2 ms |
| 15 | 14.6 / 33.7 ms | 7.6 / 14.5 ms | 24.2 / 47.2 ms | 12.9 / 27.1 ms |
| 16 | 4.7 / 9.8 ms | 2.8 / 4.9 ms | 8.0 / 17.0 ms | 4.4 / 8.0 ms |
| **14–16 (p95)** | **42.4 ms** | **33.3 ms** | **64.8 ms** | **52.0 ms** |

The emulated "before" (65 ms) matches the 66 ms k6 measured in XD01-606, so the sample models the gate. Native Postgres
draws these tiles about 1.5× faster, not the 3.5–7× guessed before. A z12/z13 tile in these containers is slower than
on the silo, because their copies never compacted the cell rollup (XD01-606). The profile's few z12/z13 tiles are cache
hits after their first draw.

## What's left

- Zoom 14 is the slowest remaining miss: its poles are still an aggregate there, counted live (13,000 centroids in a
  dense tile). Native p95 is 43 ms in Postgres. If staging (XD01-217) shows it near the budget, extend the cell rollup
  to level 20 (`CellRollupMaxZoom` 14).
- Staging re-runs gate 4 with the same script, against native Postgres.
