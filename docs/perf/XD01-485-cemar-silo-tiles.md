# XD01-485 — CEMAR silo drawn from its tiles, before and after its LOD calibration

A companion to [`XD01-485-silo-hybrid-tiles.md`](XD01-485-silo-hybrid-tiles.md), which measured COELBA. That run left
CEMAR on its previous image. This run measures CEMAR the same way, on 2026-11-30.

## Setup

- **Silo:** `geoasset-server-cemar` was recreated from `deploy/distributor-silo` (`cemar.env`) on
  `geoassets-server-silo:local`. That image was built on 2026-11-28 and includes XD01-483 and XD01-484. Through the
  gateway, the silo's `style.json` gives its tile URLs under `http://localhost:8090/silos/cemar.local/tiles/…`. No
  migration was pending; the last applied is `AddTileVersions`.
- **Data:** `geoassets_cemar` holds **337,916** features, all in the `CEMAR` organization. They all lie on São Luís
  island, in the box lon −44.40 to −44.02 and lat −2.77 to −2.41 (about 40 × 40 km). The densest 0.01° cell is
  around (−44.30, −2.53), São Luís centre. COELBA, by comparison, holds 4.17 M features across Bahia.
- **Browser:** a signed-in Chrome on the `deploy/web` app in MapLibre mode. The map canvas was **1172 × 627** px. The
  provider-pool entry was **REST**, URL `http://localhost:8090/api/geoassets`, tenant domain `cemar.local`. The pool
  also held the COELBA entry; only CEMAR's source was measured.
- **Host:** Apple M5 with Docker Desktop. PostGIS runs `postgis/postgis:16-3.5`, amd64 under emulation.

## The calibration

`GET /silos/cemar.local/tiles/lod-calibration` (XD01-439) ran with a token of a user in the CEMAR organization. The
calibration measures only the caller's own organization, so a `GeoAssets.ServiceCaller` token would have measured
nothing. It answered in **8 s**, against 32 s for COELBA.

Only 4 of the 22 asset types have CEMAR features. Each one got `RasterFromZoom` = `VectorFromZoom`: aggregates below
the switch zoom, vector features from it, and no raster tier.

| Asset type | Vector from zoom |
|---|---|
| Transformador | 13 |
| Trecho MT | 14 |
| Poste | 15 |
| Línea de baja tensión | 15 |

The 8 keys were written to `deploy/distributor-silo/cemar.tiles.env`, which is git-ignored, and the silo was recreated.
The kernel's strict `GeoAssets:Tiles` validation accepted all 8 keys. A second calibration run reported no change for
any type.

## Bytes and time per viewport (MapLibre mode, CEMAR's source only)

**How it was measured:** the same method as the COELBA run.
- The tiles in view were read from MapLibre's tile manager (`getVisibleCoordinates`).
- Each tile was fetched from the page through the map's own `transformRequest`, with `cache: no-store`. The token never
  left the page.
- **Decoded** is the MVT bytes. **Gzip** is each body compressed in the browser with `CompressionStream('gzip')`, an
  estimate of the wire size.
- **First draw** is from `jumpTo` to the map's `idle`. Each view was loaded for the first time after the silo was
  recreated, so the server's tile cache was cold.

**The views.** CEMAR's network covers one island, so Bahia's five views were mapped onto Maranhão:

| View | Centre (lon, lat) | Zoom |
|---|---|---|
| All of Maranhão | −45.00, −5.50 | 5.3 |
| Northern coast | −44.20, −2.60 | 8 |
| São Luís island | −44.21, −2.59 | 10 |
| São Luís centre | −44.30, −2.53 | 13 |
| Street level | −44.30, −2.53 | 16 |

The canvas was smaller than in the COELBA run, so each view loads fewer tiles. The tile counts below are not comparable
to COELBA's.

**With the calibration** (`cemar.tiles.env`):

| View | Tiles (with data) | Decoded | Gzip (≈ wire) | First draw | Slowest tile, warm |
|---|---|---|---|---|---|
| All of Maranhão, z5.3 | 4 (1) | 1.0 KB | 0.4 KB | 0.93 s | 13 ms |
| Northern coast, z8 | 6 (1) | 14 KB | 6 KB | 0.89 s | 12 ms |
| São Luís island, z10 | 6 (3) | **117 KB** | 42 KB | 0.91 s | 13 ms |
| São Luís centre, z13 | 12 (11) | 1.10 MB | 402 KB | 0.62 s | 39 ms |
| Street level, z16 | 6 (6) | 524 KB | 245 KB | 0.55 s | 21 ms |

**Default LOD policy.** The silo was recreated without `cemar.tiles.env` for this run, then recreated again with it.
The default tiles' URLs carry a different `{v}`, so no calibrated tile was served in their place.

| View | Tiles (with data) | Decoded | Gzip (≈ wire) | First draw | Slowest tile, warm |
|---|---|---|---|---|---|
| All of Maranhão, z5.3 | 4 (0) | 0 (nothing drawn) | — | 1.4 s | 13 ms |
| Northern coast, z8 | 6 (1) | 721 KB | 291 KB | 1.16 s | 23 ms |
| São Luís island, z10 | 6 (3) | **2.71 MB** | 1.13 MB | 1.16 s ² | 41 ms |
| São Luís centre, z13 | 12 (11) | 7.83 MB | 3.34 MB | — ¹ | 164 ms |
| Street level, z16 | 6 (6) | 524 KB (same) | 245 KB | — ¹ | 15 ms |

¹ Two measurement calls overlapped after the browser extension disconnected, and these two views were measured again.
Tile responses carry `Cache-Control: private, max-age=31536000, immutable`, so the second load came from the browser
cache and was not cold. The bytes are those of the clean second run; a tile's bytes don't depend on the cache.

² Measured while the overlapping call was loading the same view, so treat it as approximate.

**WFS baseline** (same silo, same day): one `GetFeature` through the gateway (`X-Tenant-Domain: cemar.local`) with the
z5.3 view as its `BBOX` is **10.4 MB of decoded GeoJSON**, and takes 1.5–1.7 s over three runs. It returns only the
**first 10,000 features** (`numberMatched="unknown"`), so the map shows about 3 % of the network. The tiles draw all of
it: aggregated below each type's switch zoom, every feature from it on.

**Silo health:** the highest memory sample during the runs was **275 MiB of 6 GiB** (`docker stats` every few
seconds). No query was left running on `geoassets_cemar`, and the silo logged no errors.

## What the numbers show

- **The calibration cuts the bytes of the city views:** 51× at z8, 23× at z10 and 7× at z13. Street level is
  unchanged, because every calibrated switch zoom is below z16.
- **Against WFS:** the whole network on screen at z10 is 117 KB decoded, about **89×** less than the 10.4 MB WFS page,
  which holds 10,000 of 337,916 features. The state-wide view is 1 KB, but that mostly reflects how small an area
  CEMAR's network covers; the island view is the fair comparison.
- **At state-wide zoom, the default policy draws nothing.** All four z5.3 tiles answered 204, where COELBA's default
  policy drew 2.0 MB there. The calibrated aggregates do draw (28 rendered features). The likely reason is that the
  whole island falls in one z5 tile, over the default per-tile budget; this run did not confirm it.
- **Cold first draws stay under 1.5 s** with either policy, against 12.0 s for COELBA at z8 before its calibration.
  CEMAR is about 12× smaller than COELBA and sits in a few tiles.
- **Calibration cost:** 8 s for CEMAR, against 32 s for COELBA.

Calibrating a silo after its import, as `deploy/distributor-silo/README.md` describes, holds for CEMAR as well. With
the default policy its tiles are 7–51× heavier at the city zooms and empty state-wide.
