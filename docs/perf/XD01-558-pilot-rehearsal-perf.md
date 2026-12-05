# XD01-558 — Gate 4: COELBA's tile and API latency through the gateway

**Gate:** XD01-558 gate 4 ("COELBA's tile and API p95 within the documented budgets, measured with k6 through the
gateway") · **Record of gates 1, 2:** [`docs/security/XD01-558-pilot-rehearsal.md`](../security/XD01-558-pilot-rehearsal.md)

## Budgets

| Source | What it sets |
|---|---|
| [`spatial-load-budgets.md`](spatial-load-budgets.md) (XD01-534) | p95 / p99: `bounds` 75 / 250 ms, `tiles` 50 / 200 ms, `wfs` 75 / 250 ms; < 1 % failed requests and checks; ≤ 1 % dropped iterations. A read by id, `style.json` and the entry's metadata have no budget of their own; this gate holds them to `bounds`' |
| [`gateway-rate-limits.md`](gateway-rate-limits.md) (XD01-393) | the production buckets (`tiles` 1,000 / 100 per s, `api` 500 / 10 per s, per caller), left as they are: **one `429` fails the run** |
| [`XD01-448-metropolitana-scale-gate.md`](XD01-448-metropolitana-scale-gate.md), [`XD01-449`](XD01-449-bounded-organization-catalog.md) | the scale the silo must serve — METROPOLITANA, here with all of COELBA (4.18 M features) — from PostGIS, with bounded memory |

## The profile

[`tests/perf/pilot-coelba.js`](../../tests/perf/pilot-coelba.js), run by
[`scripts/perf-pilot-coelba.sh`](../../scripts/perf-pilot-coelba.sh) from the pinned `grafana/k6` 2.4.0 image on the
`geoassets_default` network, against the **running** local stack (not the isolated test stack): the gateway
(`http://gateway:8080`), COELBA's own silo on its own Postgres, the real data. Requests at a constant arrival rate, a
15 s warm-up at a fifth of the rate, then 60 s measured; boxes and tiles from a seeded PRNG over Salvador
(−38.53 … −38.40, −13.01 … −12.90, ≈ 290,000 features), tiles at zoom 12–16 from the silo's `style.json`, reads by id
over 500 poles sampled there:

```sql
-- the pole ids file (COELBA silo database)
SELECT json_agg("Id") FROM (SELECT "Id" FROM geo_entity
  WHERE "AssetTypeId" = '00000000-0000-0000-0000-000000000004'
    AND geom_3857 && ST_Transform(ST_MakeEnvelope(-38.53, -13.01, -38.40, -12.90, 4326), 3857)
  ORDER BY md5("Id") LIMIT 500) s;
```

**Whose token.** No one types or hands over a password:

- **`service`** — the network import's `GeoAssets.ServiceCaller` client-credentials token (CIAM authority, the issuer the
  kernel accepts). It has no organization, so COELBA's tiles and `features/bounds` answer it the shared rows only — none
  in COELBA's silo. What it measures on COELBA's data is the vertical's API read,
  `GET /api/geoassets/organizations/{COELBA}/features/{id}` (`byid`, 5/s). Its tile requests (30/s) still cross the
  gateway, its token validation and rate limiter, the `/silos/coelba.local/tiles/…` route, the silo's tile route and its
  tile cache, so they are kept as the tile path's envelope (`tiles_envelope`), not as COELBA's tile number.
- **`member`** — a COELBA member's token, obtained by an authorization-code + PKCE sign-in the member does in the browser
  through the desktop (QGIS) public registration; the script only receives the code. Since XD01-605 it sends what the
  map sends for a silo entry in MapLibre mode (the Web's own requests to COELBA in the rehearsal's browser sessions, read
  from Tempo: 366 tiles, 79 `style.json`, 34 each of the four metadata reads, 4 `selection/resolve`, 3 by id):
  `tiles` 30/s, `byid` 3/s (`GET /api/geoassets/features/{id}`), `style` 1/s
  (`/silos/coelba.local/tiles/style.json`), `metadata` 1/s (`asset-types`, `layers`, `layer-rules`,
  `features/write-access`, with `X-Tenant-Domain`), ≈ 35 req/s — `byid` and `metadata` share the caller's `api` bucket,
  whose refill is 10/s. `bounds` (5/s) and `wfs` (3/s), the reads of up to 10,000 features the 09:56 run also sent,
  are not what the pilot's map sends: the Web container runs in MapLibre mode (`GEOASSETS_MAP_RENDER_MODE`, default
  `MapLibre`), where a silo is drawn from its tiles only. The Leaflet modes still draw a silo from bounded
  `features/bounds` pages (XD01-489), and a WFS entry on the gateway reads `/wfs`; neither is the pilot's. They run only
  when listed in `PERF_MEMBER_EXTRA` (`bounds`, `wfs` or both), for information, and don't gate the pilot.

```bash
scripts/perf-pilot-coelba.sh service <token file> <pole ids file> [results dir]
scripts/perf-pilot-coelba.sh member  <token file> <pole ids file> [results dir]
PERF_MEMBER_EXTRA=bounds,wfs scripts/perf-pilot-coelba.sh member <token file> <pole ids file> [results dir]
```

## Results

Host: Apple Silicon laptop, Docker Desktop 8 vCPU / 16 GB, running every local stack (kernel, gateway, two silos, COELBA's
Postgres, NeutralOperator.Server, IpBilling.Server, the Service Bus emulator on emulated SQL Server, the Web app and the
observability stack); load average ≈ 11–15 before the run.

### `service` — 2026-12-05 00:47 UTC

| Class | Requests (measured) | Failed | p50 | p95 | p99 | max | Budget p95 / p99 | |
|---|---|---|---|---|---|---|---|---|
| `byid` (COELBA's poles, by id) | 301 | 0 | 3.4 ms | **6.6 ms** | 10.4 ms | 15.4 ms | 75 / 250 ms | **pass** |
| `tiles_envelope` (tile path, empty tiles) | 1,801 | 0 | 6.5 ms | **12.2 ms** | 17.2 ms | 57.6 ms | 50 / 200 ms | **pass** |

2,210 requests, 0 failed, 0 dropped iterations, 100 % of checks, **0 `429`**. Every threshold held.

### `member` — 2026-12-05 09:56 UTC: **fail** (before XD01-605; profile with `bounds` and `wfs`)

| Class | Requests (measured) | Failed | p50 | p95 | p99 | max | Budget p95 / p99 | |
|---|---|---|---|---|---|---|---|---|
| `bounds` | 23 | 26.1 % | 24.1 s | **60 s** | 60 s | 60 s | 75 / 250 ms | **fail** |
| `tiles` | 988 | 80.2 % | 0.79 s | **25.6 s** | 35.9 s | 44.6 s | 50 / 200 ms | **fail** |
| `wfs` | 9 | 77.8 % | 60 s | **60 s** | 60 s | 60 s | 75 / 250 ms | **fail** |
| `byid` | 63 | 38.1 % | 3.6 s | **30 s** | 60 s | 60 s | 75 / 250 ms | **fail** |

1,166 requests, 72.7 % failed (k6's 60 s timeout, and the silo's `500`s), 1,424 dropped iterations (k6 reached its VU
caps), 29.8 % of checks, 233 MB received, **0 `429`**. Every threshold but the rate limiter's failed.

The cause, from the silo's log in the run's window: COELBA's own Postgres refused connections, `53300: sorry, too many
clients already` (1,419 times), followed by Npgsql connection-open timeouts and 321 failed queries. That Postgres
(`deploy/distributor-silo`, profile `own-postgres`) runs with the default `max_connections = 100` (97 usable, 53 idle at
rest), while `ConnectionStrings__GeoAssets` sets no `Maximum Pool Size`, so the silo's pool may grow to Npgsql's 100.
Member reads are the expensive path: they are served from PostGIS for a 4.18 M-feature organization (XD01-449) and add
the caller's grants, and under ≈ 41 req/s they held connections for seconds. XD01-605 sizes the connections and
profiles those reads; the gate is re-run there. No alert fired: the run lasted 75 s, shorter than the alert rules'
windows.

### `member` — 2026-12-05 12:35 UTC, after XD01-605: **fail on one number**

The silo recreated with XD01-605's settings (pool 30, `shared_buffers` 1 GB, `work_mem` 32 MB, `jit` off, `/dev/shm`
1 GB), its tile cache cold; the map's profile.

| Class | Requests (measured) | Failed | p50 | p95 | p99 | max | Budget p95 / p99 | |
|---|---|---|---|---|---|---|---|---|
| `tiles` | 1,801 | 0 | 9.1 ms | **66.0 ms** | 137.9 ms | 1.62 s | 50 / 200 ms | **fail** (p95) |
| `byid` | 180 | 0 | 9.0 ms | **21.9 ms** | 74.2 ms | 102 ms | 75 / 250 ms | **pass** |
| `style` | 61 | 0 | 8.6 ms | **19.8 ms** | 51.9 ms | 55.2 ms | 75 / 250 ms | **pass** |
| `metadata` | 61 | 0 | 8.0 ms | **17.3 ms** | 68.8 ms | 98.1 ms | 75 / 250 ms | **pass** |

2,231 requests, 0 failed, 12 dropped iterations (≤ 21 allowed), 100 % of checks, 153 MB received, **0 `429`**. No
`53300`, no failed query in the silo's or its Postgres' log in the run's window. Every threshold held but the tiles' p95,
16 ms over: the tiles a cold cache draws (p99 138 ms, max 1.6 s) are XD01-606's, with the cold low-zoom tiles of F8.

**For information, with `PERF_MEMBER_EXTRA=bounds,wfs`** (12:37 UTC, right after): 2,400 requests, **0 failed**, no
`53300` — the collapse is gone — but `bounds` p95 9.3 s and `wfs` p95 20.2 s (each a read of up to 10,000 features of a
4.18 M-feature organization; 1.5 GB received) hold the silo's CPU and connections, and every other class follows them
past its budget (`tiles` p95 1.7 s, `byid` 1.5 s), with 354 dropped iterations. A client that pages a silo's features
over `features/bounds` or WFS at these rates — a Leaflet-mode map of a silo, a WFS client — is outside the pilot's
budgets.

### What XD01-605 changed

| Cause (09:56 run) | Fix |
|---|---|
| The silo's Npgsql pool could grow to 100 against its Postgres' `max_connections` 100 → `53300` | `Maximum Pool Size` on every host's connection string: silo 30 (`SILO_DB_MAX_POOL_SIZE`), kernel 30, NeutralOperator 15, IpBilling 10 — at most 85 on the shared server; Terraform's `max_pool_size` (30) on the Azure connection strings. See `deploy/server/README.md` "Database connections" |
| COELBA's own Postgres ran Postgres' defaults (`shared_buffers` 128 MB, `work_mem` 4 MB, `jit` on) and Docker's 64 MB `/dev/shm`: the tile query's sorts spilled to disk, JIT compiled every tile query, parallel workers failed for shared memory | `silo-postgres`: `shared_buffers` 1 GB, `effective_cache_size` 3 GB, `work_mem` 32 MB, `maintenance_work_mem` 256 MB, `random_page_cost` 1.1, `jit` off, `shm_size` 1 GB (each overridable, `SILO_POSTGRES_*`); `jit` off on the Azure servers |
| The profile sent `bounds` and WFS reads the map never sends to a silo, the heaviest the silo serves | The member profile is the map's; the two are optional (`PERF_MEMBER_EXTRA`) |

The host is unchanged and still slows everything: COELBA's Postgres image is amd64-only and runs emulated on Apple
Silicon (a z12 Salvador tile ≈ 1.0–1.3 s drawn warm in Postgres, 4–7 s cold), and the load average was ≈ 11 after the runs.

## Reading it

- The tile budget of `spatial-load-budgets.md` was set on a 24,900-feature grid; Salvador is ≈ 12× denser, and the
  silo's tile cache starts cold for a new caller scope. The `member` run is the number the gate rests on. After
  XD01-605 it no longer collapses and passes every budget but the tiles' p95, which a cold cache's tiles miss by 16 ms
  on this host. XD01-606 (cell rollup for the low-zoom aggregates) left it at 66 ms: the profile's zooms 12–16 are
  vector-tier tiles, which the rollup doesn't reach (`XD01-606-silo-low-zoom-tiles.md`). XD01-607 cut those tiles'
  draw (each feature's properties read only the keys its rules and `?props=` ask for), and the member run then passed
  every budget: tiles p95 24 ms, cold cache, same host (`XD01-607-gate4-vector-tile-p95.md`). Staging (native
  Postgres) re-measures it.
- The `service` run passes because it never reaches the expensive path: 867 kB in all, against the member run's
  233 MB. It shows that the gateway, its token validation, its rate limiter and the silo's tile route add little; it
  says nothing about COELBA's data.
- The host ran every local stack at once (load average 11–15 before the run). That makes the numbers pessimistic, but
  not by four orders of magnitude, and connection exhaustion does not depend on the host's speed.
- The rate limiter stayed silent at these rates: one caller at 30–33 tile and ≤ 8 API requests per second is inside the
  production buckets, as `gateway-rate-limits.md`'s model says for one map session.
- In staging (XD01-217), run the same script against the staging gateway with a staging member's token; production
  takes no load test.
