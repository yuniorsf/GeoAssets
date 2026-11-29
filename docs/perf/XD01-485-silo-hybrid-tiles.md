# XD01-485 — distributor silo drawn from its tiles, measured on COELBA

Epic XD01-482. This is the end-to-end run of XD01-483 (gateway `/silos/{tenantDomain}/tiles/**`, prefixed `style.json`)
and XD01-484 (a REST entry with `tenantDomain`, drawn by `HybridLodMapLayerRenderer` from the silo's own style). It was
run against the local COELBA silo on 2026-11-28.

## Setup

- **Code:** `develop` at `02f1ef83`, which includes XD01-478 to XD01-484.
- **Docker:** the `deploy/server` stack (kernel and gateway) and `deploy/web` were rebuilt from it. The COELBA silo was
  recreated from `deploy/distributor-silo` (`coelba.env`), so it trusts the gateway's `X-Forwarded-Prefix`
  (`GeoAssets__ForwardedPrefix__TrustedNetworks__0=172.16.0.0/12`). No migration was pending; the last applied is
  `AddTileVersions`.
- **Data:** COELBA (`geoassets_coelba`) holds **4,169,154** features. It uses the default LOD policy and no
  calibration has been applied.
- **Browser:** a signed-in Chrome. The provider-pool entry was **REST**, URL `http://localhost:8090/api/geoassets`,
  tenant domain `coelba.local`.
- **Host:** Apple M5 with Docker Desktop. PostGIS runs `postgis/postgis:16-3.5`, amd64 under emulation.

## What was observed

- **Routing:**
  - `/silos/coelba.local/tiles/style.json` and its tiles reach COELBA, which returns 401 without a token.
  - `/silos/unknown.local/tiles/style.json` and `/silos/coelba.local/api/...` get **404 from the gateway** and never reach
    the kernel.
- **Requests at connect:**
  - REST: `asset-types`, `layers` and `layer-rules`, each with `X-Tenant-Domain: coelba.local`.
  - The silo style: `/silos/coelba.local/tiles/style.json`, 38 KB.
  - The kernel style: `/tiles/style.json`.
  - No `GET features`.
- **MapLibre mode:** the map holds the kernel's source `geoassets` (`/tiles/assets/{v}/…`) and COELBA's source
  `geoassets-silo:coelba.local/geoassets` (`/silos/coelba.local/tiles/assets/{v}/…`, 31 scoped layers). Rendered
  features: 18,735 from COELBA's tiles at z5.3 and 45,351 at z12 (Salvador). A pan re-read only the silo style.
- **Leaflet mode** (Canvas, `LeafletTileSplit` on): COELBA's style has **no raster tier**, because the default LOD
  policy has none. The split therefore falls back to the bounded `features/bounds` page at every zoom: 9.4 MB of
  GeoJSON per view, up to 6.7 s, sent with `X-Tenant-Domain`. In this state Leaflet gains nothing from the silo's
  tiles; only MapLibre mode does.
- **Cache isolation:** the kernel's tile URLs (`/tiles/…`) and COELBA's (`/silos/coelba.local/tiles/…`) are distinct
  paths, so no browser or shared cache can serve one for the other. Every tile-route answer also carries
  `Vary: X-Tenant-Domain` (asserted by the XD01-483 tests; the browser can't read it cross-origin). CEMAR was not
  recreated and still runs the previous image, so it wasn't part of this run.
- **Silo health:** memory peaked at **343 MiB of 6 GiB**. The longest query ran about 5 s, none was left running,
  and there were no out-of-memory errors.

## Bytes and time per viewport (MapLibre mode, COELBA's source only)

**How it was measured:**
- The tiles in view were read from MapLibre's tile manager (`getVisibleCoordinates`).
- Each tile was fetched from the page through the map's own `transformRequest`, with `cache: no-store`. The token never
  left the page.
- **Decoded** is the MVT bytes. **Gzip** is each body compressed in the browser with `CompressionStream('gzip')`, an
  estimate of the wire size.
- **First draw** is from `jumpTo` to the map's `idle`, on views not loaded before, so the server's tile cache was cold.

**Default LOD policy** (no calibration):

| View | Tiles (with data) | Decoded | Gzip (≈ wire) | First draw | Slowest tile, warm |
|---|---|---|---|---|---|
| All of Bahia, z5.3 | 18 (6) | 2.0 MB | **477 KB** | — (already loaded) | 64 ms |
| Recôncavo, z8 | 24 (18) | 14.4 MB | 1.44 MB | **12.0 s** | 209 ms |
| Feira de Santana, z10 | 18 (18) | 8.1 MB | 1.16 MB | 1.5 s | 131 ms |
| Salvador centre, z13 | 15 (12) | 8.1 MB | 1.5 MB | 0.8 s | 128 ms |
| Street level, z16 | 15 (15) | 1.7 MB | 291 KB | 0.5 s | 42 ms |

**WFS baseline** (XD01-478 run, same silo, 2026-11-28): one `GetFeature` page is **9.4 MB of decoded GeoJSON** and
takes 0.3–3.6 s. It returns only the **first 10,000 features** in view (`numberMatched="unknown"` beyond 100,000), so
the map is incomplete at every state-wide zoom. The tiles draw the whole network: aggregated at low zooms, every
feature from the discrete zooms on.

## After applying the calibration (same day)

1. `GET /silos/coelba.local/tiles/lod-calibration` (XD01-439) answered in 32 s. It recommended a per-type switch zoom
   for COELBA's 9 asset types between **10 and 15**, with `RasterFromZoom` = `VectorFromZoom`: aggregates below the
   switch, vector from it, and no raster tier, because no band fit the raster budgets.
2. The 18 keys were written to `deploy/distributor-silo/coelba.tiles.env`, which is git-ignored. The silo compose file
   now loads `${COMPANY}.tiles.env` into the container (PR #213); a line in the silo env file itself never reached the
   kernel. The silo was recreated, and its strict `GeoAssets:Tiles` validation accepted all 18 keys.
3. The same five views were measured again, the same way:

| View | Tiles (with data) | Decoded | Gzip (≈ wire) | First draw | Slowest tile, warm |
|---|---|---|---|---|---|
| All of Bahia, z5.3 | 15 (8) | **422 KB** (was 2.0 MB) | 134 KB | 11.9 s ¹ | 40 ms |
| Recôncavo, z8 | 24 (19) | **1.37 MB** (was 14.4 MB) | 430 KB | **3.3 s** (was 12.0 s) | 81 ms |
| Feira de Santana, z10 | 18 (18) | 1.28 MB (was 8.1 MB) | 207 KB | 1.2 s | 42 ms |
| Salvador centre, z13 | 15 (12) | 2.06 MB (was 8.1 MB) | 514 KB | 0.9 s | 61 ms |
| Street level, z16 | 15 (15) | 1.7 MB (unchanged) | 777 KB ² | 0.55 s | 62 ms |

¹ This was the first request after the silo was recreated, so its tile cache was empty. The aggregate tier reads
centroids for the whole state on the emulated amd64 PostGIS. The same view served from cache answers its slowest tile in
40 ms.

² The decoded bytes are identical to the first run; the difference is in the browser's gzip estimate, not the data.

Silo memory stayed under about 350 MiB, and no query was left running.

## Against the acceptance criteria

- **Met:**
  - COELBA draws from its tiles in MapLibre mode.
  - No tile mix-up between silos, or between a silo and the kernel.
  - Memory stays bounded and no query is left running.
  - **≥ 10× fewer bytes at state-wide zooms, after calibration:** all of Bahia is 422 KB decoded against a 9.4 MB WFS
    page, about **22×**, and the tiles show the whole network where WFS shows 10,000 features. z8 is about 7× smaller,
    with a 3.3 s cold first draw.
- **Leaflet modes: out of scope by decision (2026-11-29).** Silos are drawn from tiles in MapLibre mode only, always.
  The Leaflet modes keep the bounded GeoJSON page, because the calibration recommends no raster tier, and none is to be
  forced below the calibrated budgets (it would render over-dense tiles on the server). To view a large silo from tiles,
  use MapLibre mode.

## Before the calibration: why, and what would change it

With the **default LOD policy**, COELBA's dense asset types (poles, segments, consumer units) were discrete, with up to
`MaxFeaturesPerTile` 10,000 features per tile, from low zooms on. At z8 a tile therefore carried thousands of full
features, about 800 KB decoded per tile. Calibrating each silo after its import is part of setting it up; see
`deploy/distributor-silo/README.md`.
