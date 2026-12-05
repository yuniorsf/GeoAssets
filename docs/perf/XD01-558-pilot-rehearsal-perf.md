# XD01-558 — Gate 4: COELBA's tile and API latency through the gateway

**Gate:** XD01-558 gate 4 ("COELBA's tile and API p95 within the documented budgets, measured with k6 through the
gateway") · **Record of gates 1, 2:** [`docs/security/XD01-558-pilot-rehearsal.md`](../security/XD01-558-pilot-rehearsal.md)

## Budgets

| Source | What it sets |
|---|---|
| [`spatial-load-budgets.md`](spatial-load-budgets.md) (XD01-534) | p95 / p99: `bounds` 75 / 250 ms, `tiles` 50 / 200 ms, `wfs` 75 / 250 ms; < 1 % failed requests and checks; ≤ 1 % dropped iterations. A read by id has no budget of its own; this gate holds it to `bounds`' |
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
  through the desktop (QGIS) public registration; the script only receives the code. The map's reads on COELBA's data:
  `bounds` 5/s, `tiles` 30/s, `wfs` 3/s, `byid` 3/s (`GET /api/geoassets/features/{id}`), ≈ 41 req/s — `bounds` and `byid` share the caller's `api` bucket, whose refill is 10/s.

```bash
scripts/perf-pilot-coelba.sh service <token file> <pole ids file> [results dir]
scripts/perf-pilot-coelba.sh member  <token file> <pole ids file> [results dir]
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

### `member` — 2026-12-05 09:56 UTC: **fail**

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

## Reading it

- The tile budget of `spatial-load-budgets.md` was set on a 24,900-feature grid; Salvador is ≈ 12× denser, and the
  silo's tile cache starts cold for a new caller scope. The `member` run is the number the gate rests on, and it fails.
- The `service` run passes because it never reaches the expensive path: 867 kB in all, against the member run's
  233 MB. It shows that the gateway, its token validation, its rate limiter and the silo's tile route add little; it
  says nothing about COELBA's data.
- The host ran every local stack at once (load average 11–15 before the run). That makes the numbers pessimistic, but
  not by four orders of magnitude, and connection exhaustion does not depend on the host's speed.
- The rate limiter stayed silent at these rates: one caller at 30–33 tile and ≤ 8 API requests per second is inside the
  production buckets, as `gateway-rate-limits.md`'s model says for one map session.
- In staging (XD01-217), run the same script against the staging gateway with a staging member's token; production
  takes no load test.
