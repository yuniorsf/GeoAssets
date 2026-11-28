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

## Against the acceptance criteria

- **Done:**
  - COELBA draws from its tiles in MapLibre mode.
  - No tile mix-up between silos, or between a silo and the kernel.
  - Memory stays bounded and no query is left running.
- **Not met: "≥ 10× fewer bytes at state-wide zooms".**
  - All of Bahia (z5.3): 2.0 MB decoded against 9.4 MB, about **4.7×**. On the wire, 477 KB gzip against an
    estimated 1–2 MB for the gzipped GeoJSON.
  - z8 is **heavier** than a WFS page: 14.4 MB decoded, with a 12 s cold first draw.
  - The tiles, however, show the complete network where WFS shows 10,000 features.
- **Not met: the Leaflet modes.** They draw the silo through the GeoJSON fallback, because COELBA's style has no
  raster tier.

## Why, and what would change it

COELBA runs the **default LOD policy**. Its dense asset types (poles, segments, consumer units) are discrete, with up to
`MaxFeaturesPerTile` 10,000 features per tile, from low zooms on. At z8 a tile therefore carries thousands of full
features, about 800 KB decoded per tile. The XD01-439 calibration endpoint (`GET /tiles/lod-calibration`, now
reachable as `/silos/coelba.local/tiles/lod-calibration`) recommends per-asset-type thresholds from the silo's real
density, but **never applies them**.

The likely fix is configuration, not code:
1. Run the calibration for COELBA.
2. Apply its thresholds as the silo's `GeoAssets__Tiles__Lod__Layers__{assetTypeId}__…` environment.
3. Optionally, add a raster tier for z ≤ 9 or so, which also gives the Leaflet split real tiles.
4. Repeat this measurement.

Expect the state-wide and z8 views to drop to aggregate or raster tiles of a few hundred KB.
