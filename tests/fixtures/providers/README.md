# Provider fixture datasets (XD01-529)

Small, versioned datasets the provider suites read as committed — natively and inside a Linux container
(`scripts/test-providers-linux.sh`, also part of `scripts/test-integration.sh providers`) — to catch macOS-vs-Linux drift
of the native GDAL runtime and of the shapefile import. Every file is pinned by `SHA256SUMS`: a test reads a fixture only
through `ProviderFixtureDataset.Verified`, which fails on any other content.

The dataset: five poles in Salvador (`ProviderFixtureDataset.Poles` — id, name, WGS84 lon/lat, material, height), one of
them named `Poste São Joaquim` (non-ASCII), all of asset type `11111111-1111-1111-1111-111111111111`.

| File | Written by | Content |
|---|---|---|
| `poles.fgb` | `OgrVectorFileWriter` (FlatGeobuf, spatial index on — features in packed Hilbert R-tree order) | EPSG:4326 points; columns `id`, `name`, `material`, `height` (text) |
| `poles.parquet` | `OgrVectorFileWriter` (GeoParquet) | the same, in input order |
| `poles.pmtiles` | `OgrPMTilesArchiveWriter`, zooms 0–10, the asset type's layer named `poles` | PMTiles v3 of MVT; each feature's MVT id its 1-based input position |
| `poles-sirgas2000-utm24s.zip` | OGR's `ESRI Shapefile` driver (`ENCODING=UTF-8`), zipped with fixed entry dates | `poles.shp/.shx/.dbf/.prj/.cpg` in SIRGAS 2000 / UTM 24S (EPSG:31984, ESRI `.prj`), coordinates transformed from the WGS84 ones by OSR and rounded to the millimetre; fields `ID`, `NAME`, `MATERIAL` (C) and `HEIGHT` (N 8.2) |

Provenance: written once on 2026-12-03 on macOS arm64 with GeoAssets.Provider.Gdal's MaxRev GDAL 3.13.3.611 runtime, from
`ProviderFixtureDataset.Poles`. The suites that read them (`GeoAssets.Provider.Gdal.Tests/Fixtures/VersionedFixtureTests`,
`GeoAssets.Provider.Shapefile.Tests/VersionedShapefileFixtureTests`) also write the dataset again with the same writers and
compare it with the committed files feature for feature (tile for tile for the archive). `GeoAssets.Provider.Integration.Tests/Wire/PMTilesRangeWireTests`
(XD01-549) serves `poles.pmtiles` over HTTP Range requests and compares it with the local file tile for tile.

To change a fixture: write it the same way, replace the file, and update its line in `SHA256SUMS`
(`shasum -a 256 <file>`) in the same commit — and say why in the commit message.
