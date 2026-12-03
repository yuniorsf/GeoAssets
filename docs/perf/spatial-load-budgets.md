# PostGIS spatial load budgets — the k6 profile behind them (XD01-534)

`scripts/test-perf.sh spatial` (or `all`) boots the isolated test stack (`deploy/test/README.md`), seeds a grid of
features, and runs `tests/perf/spatial-load.js` — the map's spatial reads through the gateway, at a constant arrival
rate — against latency and error budgets. A run whose p95/p99 or error rate is over budget exits non-zero.

## What is loaded

**Data** — `deploy/test/db/seed/perf-grid.sql`, applied by `tests/e2e/suites/perf.sh` only for this phase (the bootstrap
seed, and so the smoke, orders and Playwright suites, never see it): 20,000 poles on a 200 × 100 grid every 0.002°
(≈ 220 m) from (−41.2, −12.6), in the interior of Bahia, and 4,900 low-tension wires through runs of 5 poles —
24,900 features, deterministic ids (`perf-pole-<row>-<col>`, `perf-wire-<row>-<n>`), with custom attributes and their
indexed copy. Twice: in the COELBA silo (`geoassets_coelba`, owned by COELBA) and in the kernel (`geoassets`, shared —
the kernel's callers carry no organization data scope, so its shared catalog is what they read). Re-running it changes
nothing; it ends with a `geoassets_feature_writes` announcement so a host that already cached the catalog reloads it.
`PERF_GRID_COLUMNS` / `PERF_GRID_ROWS` size it (the script reads the same variables).

**Requests** — as the COELBA operator (`org_id` COELBA), per target: the **kernel** (no tenant header, `/tiles/…`) and
the **COELBA silo** (`X-Tenant-Domain: coelba.local`, `/silos/coelba.local/tiles/…`):

| Class | Request | What PostGIS does | Default rate per target |
|---|---|---|---|
| `bounds` | `GET /api/geoassets/features/bounds?…&zoom=` — a 1580 × 1020 px desktop viewport (the map model of `docs/perf/gateway-rate-limits.md`) at zoom 15–17, ≈ 150–1,300 features | `GetInViewportAsync`: `ST_Intersects` + `ORDER BY` + `LIMIT` | 5/s (`PERF_RATE_BOUNDS`) |
| `tiles` | the style's (`/tiles/style.json`) first vector source, `…/{z}/{x}/{y}.mvt` at zoom 12–16 inside the grid, `Accept-Encoding: gzip` | `ST_AsMVT` on a tile-cache miss; a repeat is a cache hit, as in production (the server keeps tiles up to zoom 18) | 30/s (`PERF_RATE_TILES`) |
| `wfs` | `GET /wfs?REQUEST=GetFeature&TYPENAMES=geoassets:feature:<pole>&COUNT=500&BBOX=…` — a zoom-15 viewport | `GetPageAsync`: `ST_Intersects` + `LIMIT`/`OFFSET` and the bounded count | 3/s (`PERF_RATE_WFS`) |

Each request's box or tile comes from a seeded PRNG of its scenario and iteration, so every run sends the same sequence.
A 15 s warm-up (`PERF_WARMUP`, a fifth of the rates, tagged `phase:warmup`) precedes the 60 s measured window
(`PERF_DURATION`, `phase:measure`); only the measured window is judged. Total offered load with the defaults: ≈ 76
req/s (≈ 4,560 measured requests). The gateway is recreated with buckets far above it for this phase — the limiter is
what `rate-limits` tests, not what is measured here — and restored afterwards. `PERF_TARGETS=kernel|silo` narrows it.

## Budgets

Per class, the same for both targets, all configurable:

| Threshold | Default | Variable |
|---|---|---|
| `bounds` p95 / p99 | 75 ms / 250 ms | `PERF_BUDGET_BOUNDS_P95_MS`, `PERF_BUDGET_BOUNDS_P99_MS` |
| `tiles` p95 / p99 | 50 ms / 200 ms | `PERF_BUDGET_TILES_P95_MS`, `PERF_BUDGET_TILES_P99_MS` |
| `wfs` p95 / p99 | 75 ms / 250 ms | `PERF_BUDGET_WFS_P95_MS`, `PERF_BUDGET_WFS_P99_MS` |
| failed requests (non-200/204, transport errors) per class and target | < 1 % | `PERF_MAX_ERROR_RATE` (0.01) |
| failed checks (status, a non-empty feature array / FeatureCollection) | < 1 % | same |
| dropped iterations (every VU busy: the stack fell behind the offered load) | ≤ 1 % of the planned requests | same |

## Where the budgets come from

Measured on the reference machine: Apple Silicon laptop, Docker VM 8 vCPU / 8 GB, PostGIS emulated (amd64), other
work running beside it. Fresh stack per run (cold tile cache), default profile, three runs:

| Class | Target | p95 | p99 | Budget p95 / p99 |
|---|---|---|---|---|
| `bounds` | kernel / silo | 11–13 ms | 15–19 ms | 75 / 250 ms |
| `tiles` | kernel / silo | 9–10 ms | 11–15 ms | 50 / 200 ms |
| `wfs` | kernel / silo | 12–15 ms | 15–24 ms | 75 / 250 ms |

No failed request, no dropped iteration, Postgres at ≈ 980 MiB. The budgets are ≈ 5 × the measured p95 and ≈ 10 × the
p99: a run on a heavily loaded laptop (host load average ≈ 50, twice the default rates) still held them (p95 ≤ 45 ms,
p99 ≤ 90 ms), while a lost spatial index fails them — with the silo's GiST indexes dropped, `bounds` went to p95 378 ms
and `wfs` to p95 780 ms (p99 1.3 s).

**Headroom of the stack.** The limit is Postgres's memory. The test stack keeps its data on tmpfs (WAL included, ≈ 650
MiB after the seed) inside the container's limit, and every pooled connection is a backend of ≈ 10 MiB; when latency
spikes, the open model keeps sending, the hosts' pools grow (≈ 120 connections at twice the default rates) and Postgres
reaches its limit — with 1 GiB it is OOM-killed and every request fails, with 2 GiB its reclaim stalls push p99 to
0.3–1.3 s. `scripts/test-perf.sh` therefore boots the stack with `E2E_POSTGRES_MEM_LIMIT=3g` (the stack's default stays
1g). Above the defaults the results depend on the host: twice the default rates held every budget on a 2 GiB stack and
four times (≈ 300 req/s) did once (warm tile cache), but twice the rates also failed p99 in two fresh-stack runs at
2 GiB. The default profile stays well inside what the stack serves, so what it measures is the kernel's and PostGIS's
latency, not the container's limit.

## Re-measuring

```bash
scripts/test-perf.sh spatial                                    # build, boot, seed, run, tear down
scripts/test-perf.sh spatial --no-build --keep                  # reuse the images; leave the stack up afterwards
PERF_RATE_BOUNDS=10 PERF_RATE_TILES=60 PERF_RATE_WFS=6 scripts/test-perf.sh spatial --no-build   # find the knee
```

Read `TestResults/perf/spatial-summary.json` (`metrics["http_req_duration{target:silo,endpoint:bounds,phase:measure}"]`
etc., `p(95)` / `p(99)`) or `spatial.txt`. On another machine or CI runner, run the default profile three times on a
fresh stack and set each budget to about four times the worst p95/p99 seen, through the variables above.
