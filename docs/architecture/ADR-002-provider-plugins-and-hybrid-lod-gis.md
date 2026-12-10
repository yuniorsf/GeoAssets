# ADR-002 — Provider Plugin Architecture, Hybrid Assembly Discovery & Hybrid LOD GIS Stack

| | |
|---|---|
| **Status** | Implemented (2026-11-27; accepted 2026-11-26). All 7 Jira epics **XD01-413 … XD01-419** and their 20 children **XD01-420 … XD01-439** (labels `adr-002`, `provider-plugins-lod`) are merged into `develop` and Done. See [*As built — summary*](#as-built--summary) for one commit per ticket, the gate results and the open follow-ups. |
| **Scope** | `core/GeoAssets.Core`, `core/GeoAssets.Hosting.Abstractions`, `providers/GeoAssets.Provider.*`, `apps/GeoAssets.Server`, `apps/GeoAssets.Web`, `apps/GeoAssets.MAUI`, `apps/GeoAssets.Shared`, `apps/GeoAssets.FieldService.Server`, `apps/GeoAssets.IpBilling.Server`, `tools/GeoAssets.Bench.Render` |
| **Extends** | [ADR-001 — GeoAssets.Server Domain Decoupling](ADR-001-server-domain-decoupling.md) (Phase 4 Spatial Plane & Provider Pool) |
| **Supersedes** | — |

### Decisions Recorded

| # | Decision | Track / Epic |
|---|---|---|
| D1 | **Modular Plugin Entry Point (`IProviderPluginModule`)**: Provider assemblies expose an `IProviderPluginModule` (`PluginId`, `SupportedHosts`, `RegisterServices`) discovered and executed *before* `IServiceProvider` is built — supporting full MS.DI constructor injection and multi-port registration (`IProviderPlugin`, `IVectorTileSource`, `IRasterTileSource`, `IAssetExporter`). MEF (`System.ComponentModel.Composition`) is **not** used for providers. | Track 1–2 (`XD01-414`, `XD01-415`) |
| D2 | **Hybrid Assembly Discovery**: Server hosts discover external plugins from a configurable directory (`plugins/providers/`) via isolated `PluginLoadContext : AssemblyLoadContext` + `AssemblyDependencyResolver` (including `LoadUnmanagedDll`). Blazor WASM and MAUI use trimming-safe `StaticAssemblyPluginSource` over bundled assemblies. | Track 2 (`XD01-415`) |
| D3 | **Shared-Contract Boundary in `GeoAssets.Core`**: Every port crossing plugin boundaries (`IAssetProvider`, `IProviderPlugin`, `IProviderPluginModule`, `IProviderCapabilities`, `IWorkbookReader`, `TileAddress`, `IVectorTileSource`, `IRasterTileSource`, `ILodPolicy`, `ITileCache`, `ITileInvalidation`) lives in `GeoAssets.Core` (`AssemblyLoadContext.Default`) so composite providers (e.g., Hybrid LOD) never hit cross-ALC `InvalidCastException`. | Track 1, 4 (`XD01-414`, `XD01-417`) |
| D4 | **Capability-Driven Map Rendering**: Replace all 7 `is IWmsProvider` runtime type-switches with `IProviderCapabilities` (resolved through `UnwrapToConcrete()`) and an extensible `IProviderMapLayerRenderer` strategy chain so WMS, MVT, PMTiles, COG, and Hybrid LOD layers plug in without editing `GeoAssets.Shared` UI components. | Track 1, 5 (`XD01-414`, `XD01-418`) |
| D5 | **Single Native GDAL Boundary**: Consolidate all GDAL-backed formats (`FileGeodatabase`, `PMTiles`, `FlatGeobuf`, `GeoParquet`, `COG`) under one `GeoAssets.Provider.Gdal` plugin boundary with a single `GdalBase.ConfigureAll()` initializer inside one `PluginLoadContext`. | Track 6 (`XD01-419`) |
| D6 | **Server-Side Tiling & 3-Tier Hybrid LOD**: Evolve map rendering from viewport GeoJSON dumps to PostGIS `ST_AsMVT` vector tiles (`geom_3857` GiST) + `SkiaRasterTileSource` (EPSG:3857, 2×2 metatile) driven by one style source (`LayerResolver`), density-calibrated `ILodPolicy` (`Aggregate → Raster → Vector MVT` + `Editable GeoJSON` overlay), authenticated immutable tile caching `(orgScope, grantScopeHash, layerVersion)`, and `MapRenderMode.MapLibre` behind `IMapInterop`. | Track 4–6 (`XD01-417`…`XD01-419`) |
| D7 | **Fail-Fast vs. Host-Skip Semantics**: Incompatible `SupportedHosts` skip cleanly; broken loads (`ReflectionTypeLoadException`), duplicate `PluginId`, or invalid `LodPolicy` thresholds fail fast at startup. Tile endpoints bypass full-catalog `WarmCacheAsync`. | Track 1, 2, 4, 6 |

---

## Context

Following the completion of ADR-001 (`XD01-385`), `core/`, `verticals/`, `workflow/`, `ipbilling/`, `projects/`, and `apps/GeoAssets.Shared/` achieved zero `<ProjectReference>` links and zero `using GeoAssets.Provider.*` directives. However, two converging architectural audits revealed critical limitations:

1. **Provider Coupling Audit**: While `IProviderPlugin` and `ProviderPluginRegistry` exist, all host composition roots (`GeoAssets.Server`, `GeoAssets.Web`, `GeoAssets.MAUI`, `GeoAssets.FieldService.Server`, `GeoAssets.IpBilling.Server`, `GeoAssets.NeutralOperator.Server`) statically link provider `.csproj` files and call `AddGeoAssets*()` manually. Several SOLID smells remain (`IWorkbookReader` owned by `GeoAssets.Provider.Xlsx`, 7 `is IWmsProvider` branches in `GeoAssets.Shared` bypassing `UnwrapToConcrete()`, `.zip`-hardcoded `INativeFilePicker`, mixed plugin/tool registrations in `Shapefile`, and silent `FirstOrDefault` ID collisions in `ProviderPluginRegistry`).
2. **GIS Storage & Map Rendering Review**: PostGIS storage is sound, but retrieval and rendering operate as unthrottled viewport GeoJSON dumps with client-side zoom filtering, live uncached EPSG:4326 WMS rendering, and per-feature Leaflet SVG/Canvas layers. Moving to state-of-the-art MVT + Raster Hybrid LOD + Cloud-Native formats (`PMTiles`, `FlatGeobuf`, `GeoParquet`, `COG`) requires providers to contribute multiple optional ports (`IVectorTileSource`, `IRasterTileSource`, `ITileInvalidation`, `ILodPolicy`) and native GDAL drivers cleanly.

---

## Part 1 — Target Architecture

```mermaid
flowchart TD
    subgraph DefaultALC ["Default AssemblyLoadContext — Shared Contracts"]
        Core["GeoAssets.Core\n• IProviderPluginModule / IProviderPlugin\n• IProviderCapabilities / IWorkbookReader\n• TileAddress / IVectorTileSource / IRasterTileSource\n• ILodPolicy / ITileCache / ITileInvalidation\n• ProviderPluginRegistry (Fail-Fast)"]
        HostAbs["GeoAssets.Hosting.Abstractions\n• IGeoAssetsModule / IModuleMiddleware\n• PluginLoadContext (ALC + Native GDAL Resolver)\n• DirectoryPluginAssemblySource"]
    end

    subgraph ServerPlugins ["Server Hosts — Isolated Dynamic Plugins (plugins/providers/)"]
        PG["GeoAssets.Provider.PostgreSQL\n• PostgresProviderPluginModule\n• PostgresVectorTileSource (ST_AsMVT)\n• Dirty-Tile Invalidation"]
        Raster["SkiaRasterTileSource\n(EPSG:3857, 2x2 Metatile)"]
        GDAL["GeoAssets.Provider.Gdal (Single Native Boundary)\n• FileGeodatabase • PMTiles\n• FlatGeobuf • GeoParquet • COG"]
    end

    subgraph ClientPlugins ["Blazor WASM & MAUI — StaticAssemblyPluginSource"]
        Rest["GeoAssets.Provider.Rest (Debounced + Cancellable)"]
        OGC["GeoAssets.Provider.WFS / WMS"]
        Shp["GeoAssets.Provider.Shapefile"]
        Offline["MAUI Offline PMTiles\n(SqliteLocalVectorTileCache)"]
    end

    subgraph ClientUI ["GeoAssets.Shared — Capability-Driven Map & UI"]
        Strat["IProviderMapLayerRenderer Strategy Chain\n• VectorFeatureMapLayerRenderer\n• WmsMapLayerRenderer\n• HybridLodMapLayerRenderer (MapLibre / Leaflet)"]
        Form["ProviderConfigForm\n(Generic BinaryFile via field.Accept)"]
    end

    HostAbs --> ServerPlugins
    Core --> ClientPlugins
    ServerPlugins -.->|"shared contracts only"| Core
    ClientPlugins -.->|"shared contracts only"| Core
    ClientUI --> Core
```

### Non-Negotiable Invariants
- **Core Database Encapsulation (Invariant 1)**: `ProviderPostgreSqlReferenceTests` remains green. Only `GeoAssets.Server` loads `GeoAssets.Provider.PostgreSQL`.
- **Zero Non-Composition-Root Provider Imports**: No endpoint, UI, or domain project may contain `using GeoAssets.Provider.*`.
- **Zero `is IWmsProvider` in UI/Map Components**: All render dispatch uses `IProviderCapabilities` (via `UnwrapToConcrete()`) and `IProviderMapLayerRenderer`.
- **Single Native GDAL Boundary**: `GdalBase.ConfigureAll()` initializes once in one `PluginLoadContext`.
- **No Full-Catalog Warmup for Tile Requests**: Tile endpoints never invoke `PostgresAssetProvider.WarmCacheAsync`.

---

## Part 2 — Code Smells & Evidence (Pre-Implementation Audit)

1. **Compile-Time Composition Root Coupling (OCP)**: `apps/GeoAssets.Web/Program.cs:162-165` manually calls `AddGeoAssetsRest/Wfs/Wms/Shapefile()`; `apps/GeoAssets.Server/Modules/ServerModules.cs:22-23` hardcodes built-in module instances; `apps/GeoAssets.MAUI/MauiProgram.cs:183` registers `IGeoCoreClient` without `ProviderPluginRegistry`.
2. **DIP Violation (`IWorkbookReader`)**: `apps/GeoAssets.IpBilling.Server/IpBilling{Fiscalizacao,Levantamento,Oficio}RestApiExtensions.cs:3-4` import `using GeoAssets.Provider.Xlsx;` solely to inject `IWorkbookReader` because the interface lives in the concrete provider project.
3. **OCP/LSP Type-Switching (`is IWmsProvider`) + Decorator Bug**: Repeated across 7 call sites (`ProviderPoolPanel.razor:66`, `ProviderPoolPanel.razor.cs:114,124,184,284`, `MapContainer.razor.cs:172,360`, `ProviderConnectionMapRenderer.cs:49`) without `UnwrapToConcrete()`. GeoJSON Import/Export buttons in `ProviderPoolPanel.razor:63-79` lack raster guards.
4. **Leaky Abstraction (`BinaryFile` → `.zip`)**: `ProviderConfigForm.razor:55` defaults `accept` to `.zip` and `ProviderConfigForm.razor.cs:62-65` unconditionally calls `INativeFilePicker.PickZipArchiveAsync()`, blocking `.pmtiles`, `.fgb`, `.parquet`, and `.tif`.
5. **Conflated Responsibilities in `providers/`**: `AddGeoAssetsShapefile()` (`ShapefileServiceExtensions.cs:12-18`) registers `IProviderPlugin` alongside `IShapefileExportService` and `IBdgdPonnotImportService` (side-effect in `FieldService.Server`).
6. **Silent Duplicate-ID Shadowing**: `ProviderPluginRegistry.Find` (`ProviderPluginRegistry.cs:16-17`) uses `FirstOrDefault` instead of failing fast on duplicate `Id`.
7. **GIS Retrieval & Rendering Bottlenecks**: No zoom parameter reaches the server (`RenderQueryOptions`), full-table `WarmCacheAsync` per org runs even for WMS tiles, uncached EPSG:4326 SkiaSharp PNGs, uncancelled/undebounced `moveend`/`zoomend` fetches in `RestAssetProvider.cs:115`, culture-sensitive bbox URLs (`RestAssetProvider.cs:103,114,189`), and `styleMap` dropped on raw-JSON pan (`MapInteropService.cs:117-123`).

---

## Part 3 — Unified 7-Track Roadmap & Jira Traceability

| Track | Epic | Child Tasks | Scope Summary |
|---|---|---|---|
| **Track 0** | [XD01-413](https://xdicor.atlassian.net/browse/XD01-413) | [XD01-420](https://xdicor.atlassian.net/browse/XD01-420) | `tools/GeoAssets.Bench.Render` 200k-feature PostGIS benchmark; record `z8`/`z12`/`z16` baseline in `docs/perf/render-baseline.md`. |
| **Track 1** | [XD01-414](https://xdicor.atlassian.net/browse/XD01-414) | [XD01-421](https://xdicor.atlassian.net/browse/XD01-421), [XD01-422](https://xdicor.atlassian.net/browse/XD01-422), [XD01-423](https://xdicor.atlassian.net/browse/XD01-423), [XD01-424](https://xdicor.atlassian.net/browse/XD01-424) | `IProviderPluginModule` + `ProviderHostTargets` + fail-fast `ProviderPluginRegistry`; `IProviderCapabilities` + `IProviderMapLayerRenderer` eliminating `is IWmsProvider`; move `IWorkbookReader` to `GeoAssets.Core`; generalize `INativeFilePicker`/`ProviderConfigForm`; split `ShapefileServiceExtensions` + architecture guardrails. |
| **Track 2** | [XD01-415](https://xdicor.atlassian.net/browse/XD01-415) | [XD01-425](https://xdicor.atlassian.net/browse/XD01-425), [XD01-426](https://xdicor.atlassian.net/browse/XD01-426), [XD01-427](https://xdicor.atlassian.net/browse/XD01-427), [XD01-428](https://xdicor.atlassian.net/browse/XD01-428) | `IProviderPluginModule` across Rest/WFS/WMS/Shapefile/PostgreSQL; `StaticAssemblyPluginSource` + `AddDiscoveredProviderPlugins` (WASM/MAUI trimming-safe); `PluginLoadContext` (ALC + `LoadUnmanagedDll`) + `DirectoryPluginAssemblySource`; host migrations (`Web`, `MAUI`, `Server`) + dynamic packaging. |
| **Track 3** | [XD01-416](https://xdicor.atlassian.net/browse/XD01-416) | [XD01-429](https://xdicor.atlassian.net/browse/XD01-429), [XD01-430](https://xdicor.atlassian.net/browse/XD01-430) | Existing-path quick wins: 150ms debounce, cancellable REST fetches, diff render, `styleMap`/culture fixes; SQL `MinZoom`/`MaxZoom` + `LIMIT`, compact JSON + compression, NTS `Multi*` & `JsonSerializerOptions` fixes. |
| **Track 4** | [XD01-417](https://xdicor.atlassian.net/browse/XD01-417) | [XD01-431](https://xdicor.atlassian.net/browse/XD01-431), [XD01-432](https://xdicor.atlassian.net/browse/XD01-432), [XD01-433](https://xdicor.atlassian.net/browse/XD01-433), [XD01-434](https://xdicor.atlassian.net/browse/XD01-434) | Shared tile/LOD contracts in `GeoAssets.Core`; PostGIS `geom_3857` GiST migration + `PostgresVectorTileSource` (`ST_AsMVT`) + after-commit dirty-tile invalidation; `SkiaRasterTileSource` (3857, 2×2 metatile); authenticated `/tiles/{layer}/{v}/{z}/{x}/{y}.mvt|.png` & `/tiles/style.json` with immutable caching. |
| **Track 5** | [XD01-418](https://xdicor.atlassian.net/browse/XD01-418) | [XD01-435](https://xdicor.atlassian.net/browse/XD01-435), [XD01-436](https://xdicor.atlassian.net/browse/XD01-436) | `MapRenderMode.MapLibre` (`geoassets.maplibre.js`, bearer `transformRequest`, `terra-draw`, GPU hit-testing); `HybridLodMapLayerRenderer` strategy, GeoJSON edit overlay with MVT ID hide, interim Leaflet raster/vector split. |
| **Track 6** | [XD01-419](https://xdicor.atlassian.net/browse/XD01-419) | [XD01-437](https://xdicor.atlassian.net/browse/XD01-437), [XD01-438](https://xdicor.atlassian.net/browse/XD01-438), [XD01-439](https://xdicor.atlassian.net/browse/XD01-439) | Unified `GeoAssets.Provider.Gdal` plugin (`FileGeodatabase`, `PMTiles`, `FlatGeobuf`, `GeoParquet`, `COG`) with single native initializer; MAUI offline PMTiles packs via `SqliteLocalVectorTileCache`; per-`(org, assetType)` density LOD calibration job + fail-fast `LodPolicy` startup validation. |

### As built — directory plugin loader (XD01-427)

`core/GeoAssets.Hosting.Abstractions/Plugins/` (namespace `GeoAssets.Hosting.Abstractions.Plugins`; the project now references `GeoAssets.Core`):

- **`PluginLoadContext : AssemblyLoadContext`** (one per plugin, not collectible) resolves the plugin's private dependencies from its folder through its `.deps.json` (`AssemblyDependencyResolver`). **Sharing rule (D3)**: an assembly the host has (its trusted platform assemblies, or already loaded in `AssemblyLoadContext.Default`) comes from the host — always for the shared contracts (`GeoAssets.Core`, `GeoAssets.Identity`, `GeoAssets.Hosting.Abstractions`, `Microsoft.Extensions.*`), whatever version the plugin asks for; for any other assembly only when the host's version is at least the requested one, else the plugin's copy. An assembly the host doesn't have comes from the plugin's folder. **Native libraries** (`LoadUnmanagedDll`): the `.deps.json` native assets for the running RID first (`runtimes/<rid>/native/*`), then — for a library it doesn't list — the plugin folder, then `runtimes/<rid>/native/` for the running RID and its portable `<os>-<arch>`, trying the platform's file names (`gdal` → `gdal.so`/`libgdal.so`, `.dylib`, `gdal.dll`); otherwise the runtime's default probing.
- **`DirectoryPluginAssemblySource : IPluginAssemblySource, IPluginLoadContextRegistry`** reads `GeoAssets:ProviderPlugins:Directory` (default `plugins/providers`, relative to the host's base directory): every subfolder `<PluginName>/<PluginName>.dll` (except `runtimes` and dot-folders), then — only when the host sets `GeoAssets:ProviderPlugins:FlatFilePattern` (e.g. `GeoAssets.Provider.*.dll`; the provider naming stays in the host's configuration, not in `core/`) — every matching `.dll` directly in the root, each in its own context, once. Fails fast (D7) on a missing directory, a folder without its entry assembly, two plugins with one name, an unloadable entry assembly, unreadable types, or an entry assembly with no public `IProviderPluginModule`.
- **`AddProviderPluginsFromDirectory(services, configuration, hostTarget|options, params additionalSources)`** runs one `AddDiscoveredProviderPlugins` over the additional sources (e.g. a `StaticAssemblyPluginSource`) plus the directory and registers the directory as the `IPluginLoadContextRegistry` singleton. A configured directory must exist; the unconfigured default is skipped when absent.
- **Packaging a plugin** (XD01-428): build it with `<EnableDynamicLoading>true</EnableDynamicLoading>` and reference the shared contracts with `<Private>false</Private><ExcludeAssets>runtime;native</ExcludeAssets>` (so neither they nor their packages' native files are copied); copy its whole build output, `.deps.json` and `runtimes/` included, to `plugins/providers/<EntryAssemblyName>/`. Fixtures: `tests/GeoAssets.PluginFixtures.*`.

### As built — host migrations & packaging (XD01-428)

- **`GeoAssets.Web`** (`ProviderHostTargets.Browser`): `AddWebProviderPlugins` (`apps/GeoAssets.Web/Extensions/WebProviderPluginExtensions.cs`) runs `AddDiscoveredProviderPlugins` over `StaticAssemblyPluginSource().Add<Rest…>().Add<Wfs…>().Add<Wms…>().Add<Shapefile…>()` and keeps `AddGeoAssetsShapefileTools()` (the Shapefile module registers only the plugin); the hand-written `AddGeoAssets*()` calls and `AddSingleton<ProviderPluginRegistry>()` are gone. Same plugins (`rest`, `shapefile`, `wfs`, `wms`) and tools as before.
- **`GeoAssets.MAUI`** (`ProviderHostTargets.MobileDesktop`): `AddDiscoveredProviderPlugins` over `StaticAssemblyPluginSource().Add<RestProviderPluginModule>()` — the one provider it bundles — so it now has the `rest` plugin and a `ProviderPluginRegistry` too. Since XD01-438 the source also adds `PMTilesProviderPluginModule` (offline map packs, `pmtiles`).
- **`GeoAssets.Server`** (`ProviderHostTargets.Server`): `Program.cs` calls `AddProviderPluginsFromDirectory` right after `AddServerCatalogPool`; PostgreSQL stays static (Invariant 1): the `postgres-spatial` module registers it through `PostgresProviderPluginModule` (`AddDiscoveredProviderPlugins` with a static source) instead of `AddGeoAssetsPostgres()`, so it is registered once, still only while the module is enabled (invariant I5), and a drop-in plugin claiming `postgres` fails the startup. No provider is directory-loaded yet, and the published output has no `plugins/providers/` (an absent default directory is skipped).
- **Packaging** (opt-in): `build/GeoAssets.ProviderPlugins.targets`, imported at the end of `GeoAssets.Server.csproj`. A `<ProviderPlugin Include="…csproj" />` item is built before the host but not referenced (`ReferenceOutputAssembly="false"`, kept out of the host's `.deps.json`), and its whole build output is copied to `$(ProviderPluginsDirectory)/<EntryAssemblyName>/` (default `plugins/providers`) of the build output (`CopyProviderPluginsToOutputDirectory`) and of the publish output (`AddProviderPluginsToPublish`, as `ResolvedFileToPublish`) — so of the Docker image too, whose restore layer copies the targets file. The build fails when a listed plugin isn't built with `EnableDynamicLoading` (no `.runtimeconfig.json`), has no `.deps.json`, or copies a shared contract (`GeoAssets.Core`/`Identity`/`Hosting.Abstractions`). `ProviderPostgreSqlReferenceTests` also counts `ProviderPlugin` items, so the PostgreSQL provider can't be shipped as one by another host.

### As built — PostGIS vector tiles & dirty-tile invalidation (XD01-432)

`providers/GeoAssets.Provider.PostgreSQL`:

- **Migration `AddGeoEntityGeom3857`** (`GeoAssetsDbContext`, applied by the kernel at startup like the rest of its chain; on a populated database it is a table rewrite to apply by hand first — [runbook](../runbooks/geo-entity-table-rewrites.md), XD01-467): `geom` becomes `geometry(Geometry,4326)` — existing rows without an SRID take 4326, rows of another SRID are reprojected; from then on PostGIS refuses a write of another SRID and gives an SRID-less one 4326. `geom_3857 geometry(Geometry,3857)` is a stored generated `ST_Transform(geom, 3857)` (clipped to ±85.0511287798066° first; a geometry wholly beyond is empty), backfilled by the migration and kept by PostgreSQL on every write, with the GiST index `IX_geo_entity_geom_3857`. EF Core does not map `geom_3857`.
- **`PostgresVectorTileSource : IVectorTileSource`** (scoped, `AddPostgresVectorTileSource`, registered by the kernel's `PostgresSpatialModule`): one statement per tile — `ST_TileEnvelope` (margin = buffer) over `geom_3857`, `ST_SimplifyPreserveTopology` (one tile unit; `ST_Simplify` keeping collapsed geometries since XD01-457), `ST_AsMVTGeom` (extent 4096, buffer 64), `ST_AsMVT` per layer concatenated in the request's order. A layer id is an asset type id. A layer the `ILodPolicy` (the host's, else vector everywhere) calls `Hidden` is left out, and the asset types' own `MinZoom`/`MaxZoom` hide their features in the SQL; an `Aggregate` layer is a 64×64 grid of points with `count` (each feature counted once per zoom, at its centroid — since XD01-457 the stored, GiST-indexed `geom_3857_centroid` of migration `AddGeoEntityGeom3857Centroid`). Properties: `id`, `name`, `assetTypeId`, `layerId` (override, when set) and the custom attributes the type's layer rules read (never shadowing those four); aggregates carry `assetTypeId` and `count`. At most `MaxFeaturesPerTile` (default 10 000) discrete features, by layer then ordinal id — and, since XD01-457, at most a layer's own budget of each layer (`TileFeatureBudget` in Core, from `GeoAssets:Tiles:Budget`; unset = the tile's, as before). Scoped like `PostgresAssetRenderQuery` (tenant-stamped transaction, the caller's organization's rows and the shared ones). A cancelled request throws before the database; a started read runs under its own 30 s timeout.
- **After-commit invalidation**: with an `ITileInvalidation` (resolved from the container; none registered = nothing tracked), `PostgresAssetProvider`'s writes (`Add`, `Update`, `AddRange`, `Delete`, `Clear`, `LoadAll`), `PostgresAssetMutationBatchApplier`'s batches and `PostgresFeatureBulkImporter`'s chunks and replacing completions hand it, once and only after their commit, a `DirtyTileRegion` per distinct box the written features had before or have after the write (one region of their union beyond 256). Inside a caller's transaction the provider keeps the regions and the batch applier publishes them after its commit — never for a batch that rolled back or was already applied. A failing invalidation is logged and counted (`geoassets.tiles.invalidations`, tags `writer`, `outcome=published|failed`), never thrown; the provider's synchronous writes don't wait for it.

### As built — SkiaSharp raster tiles (XD01-433)

`apps/GeoAssets.Server/Rendering/` (namespace `GeoAssets.Server.Rendering`; SkiaSharp stays out of `GeoAssets.Core`):

- **`SkiaFeaturePainter`** is the WMS GetMap painter, extracted from `WmsEndpointExtensions`: it draws `RenderableFeature`s in the color their render query resolved (`RenderStyle` → `LayerResolver`) through a **`PixelTransform`** — `LonLat(box, width, height)` for WMS (EPSG:4326, the same arithmetic as before) or `WebMercator(originX, originY, metersPerPixel)` for tiles. Polygons, then lines, then points; a point is a 5 px circle, so nothing reaches more than `MaxSymbolOverhang` (5.75 px) past its geometry. GetMap's image is pixel-identical to the pre-extraction renderer (`WmsRenderingRegressionTests`).
- **`SkiaRasterTileSource : IRasterTileSource`** (scoped; `AddSkiaRasterTileSource()`, called by the kernel's `Program.cs` next to the generic `IAssetRenderQuery`, `TryAdd` — a module's own raster source wins) draws 256 × 256 PNG tiles over whichever `IAssetRenderQuery` the request resolves (the PostGIS pushdown under `postgres-spatial`), in its tenant scope. A tile is cut from its `MetatileSpan` × `MetatileSpan` metatile (`TileAddress.Metatile`, 2 × 2 by default): one read per layer and one drawing for the block, read and drawn `SymbolBuffer` (8 px) past its edge so a symbol on or near a metatile edge is whole on both sides; `GetMetatileAsync` answers every tile of the block from that one drawing (for a cache to keep the neighbours). A layer id is an asset type id; layers are drawn bottom first, each read with `RenderQueryOptions { AssetTypeId, Zoom = z, MaxCount = what the earlier layers left }` of `MaxFeatures` (default 10 000 per metatile), so the asset types' own zoom ranges hide their features; a layer the `ILodPolicy` (the host's, else none hidden) calls `Hidden` is not read, and any other tier is drawn as its features. A tile with no pixel drawn is `TilePayload.Empty("image/png")` (the endpoint decides between `204` and a transparent PNG). A cancelled request throws `OperationCanceledException` — before the first read, or after a read (the PostGIS render query answers a cancelled read with no features) — never an empty tile.
- Points and polygons cut from a metatile are pixel-identical to the same tile drawn alone; a long anti-aliased stroke can differ by a few coverage levels across frames (Skia rasterizes a path clipped to its canvas), never by a gap.

### As built — authenticated tile endpoints & immutable caching (XD01-434)

`apps/GeoAssets.Server/Tiles/` (namespace `GeoAssets.Server.Tiles`), registered (`AddTileServing`) and mapped (`MapTileApi`) by the `postgres-spatial` module; `MemoryTileCache` is in `GeoAssets.Core.Rendering`:

- **Routes** (all `features:read`, as WMS; none loads the caller's organization catalog — `WithoutOrganizationCatalogWarmup()` makes `UseOrganizationAssetCatalogs` skip them, so a tile request never runs `WarmCacheAsync`): `GET /tiles/style.json[?layers={set}]`, `GET /tiles/{set}/{v}/{z}/{x}/{y}.mvt`, `GET /tiles/{set}/{v}/{z}/{x}/{y}.png`. A set (`TileLayerSetDescriptor`) is `assets` — every asset type the caller's organization sees, polygons → lines → any-geometry → points, then name and id — or one visible asset type's id; a layer id is the asset type id. 400 for a set/`{v}` outside `TileKeySegment` or a zoom/column/row outside the pyramid, 401/403 by the policy, 404 for a set the caller does not see, 304 on an `If-None-Match` of the tile's content `ETag`.
- **Tiers per format**: a `.mvt` tile carries the set's layers that are `Vector` or `Aggregate` at its zoom, a `.png` tile the `Raster` ones (`ILodPolicy` within each type's own zoom range), so each tier travels once; a format with no layer at that zoom answers the empty tile without asking a source. The policy is `GeoAssets:Tiles:Lod` (`RasterFromZoom`/`VectorFromZoom`, per type under `Lod:Layers:{assetTypeId}`), vector at every zoom by default; invalid thresholds — and, since XD01-439, unknown keys and non-GUID layer ids — fail the startup (D7). A host's own `ILodPolicy` wins.
- **Empty tiles**: `.mvt` → `204 No Content` (MapLibre takes it as an empty tile); `.png` → a transparent 256 px PNG (`200`), since a raster source expects an image.
- **Compression**: a drawn vector tile is gzip-encoded once (`CompressionLevel.Optimal`) and cached encoded; served with `Content-Encoding: gzip` + `Vary: Accept-Encoding` (decoded, under another `ETag`, for a client that refuses gzip). The response compression middleware never touches it (MVT is not in its MIME types, and an encoded response is skipped); PNG is not compressed again; `style.json` is JSON, compressed by the middleware.
- **`{v}`** (`TileVersions`) is `{style}-{epoch}-{flush}.{generation}`: `{style}` the set's style hash (types' zoom ranges, colors, default layers, geometry; every layer; the types' layer rules; LOD thresholds), `{epoch}` random per process (a restart never reuses a URL), `{flush}` bumped when a write is too large to evict tile by tile, `{generation}` bumped by every committed write's invalidation. `style.json` publishes the current `{v}` in every tile URL and in `metadata."geoassets:version"` (`Cache-Control: private, no-cache` + `ETag`); a client re-reads it (e.g. after its own write) to learn a new `{v}`. A tile under the current cache version at a generation not ahead of the process's is `Cache-Control: private, max-age=31536000, immutable` — a URL only ever answers bytes at least as new as the generation it names; any other `{v}` gets the current tile with `private, no-cache`.
- **Server cache**: `MemoryTileCache` (`ITileCache` unless a host registers one; `GeoAssets:Tiles:CacheMaxMegabytes`, default 256): LRU by bytes, one lock, every entry indexed by tile so `RemoveAsync(range)` walks the smaller of the range and what is cached at its zoom. Keys are `TileCacheKey(scope, set, cacheVersion = {style}-{epoch}-{flush}, tile, format)` with the scope (`TileScopeResolver`) = the caller's organization (`N` form; all zeros for an organization-less caller) and the hash of its organization's active grants (resource organization, type, scope, actions) — two callers whose rows could differ never share an entry. Only zooms up to `GeoAssets:Tiles:MaxCachedZoom` (default 18) are cached; deeper tiles are drawn per request. A raster tile is drawn with its whole 2 × 2 metatile (`IRasterMetatileSource`, implemented by `SkiaRasterTileSource`), every tile of which is cached, and concurrent requests for one metatile share one drawing.
- **Invalidation** (`TileInvalidation`, the host's `ITileInvalidation` — what the PostGIS writers call after each commit): advances the generation first, then evicts each region's `TileRanges(1/32 tile)` (a raster tile's 8 px symbol buffer, which covers the MVT's 64/4096) at the zooms up to `MaxCachedZoom`; a write whose ranges hold more than `GeoAssets:Tiles:MaxEvictedTilesPerWrite` (default 65,536) tiles flushes instead (`{flush}` + 1, every old entry orphaned and aged out by the LRU). A tile drawn while a write was invalidated is removed again right after it is cached (the generation moved), so a pre-commit drawing never outlives the eviction. A rolled-back batch is never invalidated (XD01-432). Process-local as built here: a second kernel replica had its own cache and epoch and did not see the first one's invalidations, and every write advanced every client's `{v}` — both fixed by XD01-458 (below).
- **`style.json`** (`TileStyleDocument`): MapLibre style v8; source `geoassets` (`type: vector`, `tiles: ["{origin}/tiles/{set}/{v}/{z}/{x}/{y}.mvt"]`, `scheme: xyz`, `minzoom` 0, `maxzoom` = `MaxCachedZoom` raised to the highest first zoom of a layer, `promoteId: "id"`) and, when a layer has a raster tier, `geoassets-raster` (`type: raster`, `tileSize` 256, `.png`). `{origin}` is the gateway's `X-Forwarded-Proto`/`Host`/`Prefix` when present, else the request's. Layers bottom first: the raster layer over the raster zooms, then per type (`source-layer` = its id) fills, polygon outlines, lines, points (geometry-type filtered; a type restricted to one geometry gets only its layers; the point layers ordered densest type first by first vector zoom, so sparse equipment is drawn above poles — XD01-632) over its vector zooms and aggregate circles over its aggregate zooms (XD01-629: no outline, at most half a cell wide — 4 px of the 64 × 64 grid's 8 px cells, so neighbours at most touch — with radius and opacity on a log scale of `count`, 1–64 features at z12 and both bounds doubled per zoom out) (`maxzoom` exclusive = last zoom + 1). Colors are `LayerResolver` as an expression over the properties the vector tiles carry (`layerId` override → first matching rule by priority → default layer → type color), so a feature is the color the raster tiles and WMS paint it; paint follows `SkiaFeaturePainter` (5 px points, 2 px lines, 35 % fills, 1.5 px outlines) — except that a type's points grow with zoom from its first vector zoom, 2 → 5 px over three zooms and 6 px two zooms later, outline 0.5 → 1.5 px (XD01-631), so a dense network's poles stay apart at street level. No `glyphs`/`sprite`.
- **Metrics** (meter `GeoAssets`): `geoassets.tiles.requests` (`format`, `cache=hit|miss|uncached`), `geoassets.tiles.render.duration` (ms, `format`), `geoassets.tiles.size` (bytes sent, `format`), `geoassets.tiles.cache.invalidations` (`outcome=evicted|flushed`).
- **Gateway**: `/tiles/**` is a kernel catch-all route (with its silo routes) and is limited by `RateLimiting:Tiles`, with `/wms` and `/wfs`.
- **Bench** (`tools/GeoAssets.Bench.Render tiles`): the vector tiles covering each viewport, through a copy of the source's statement (byte-for-byte equal to `PostgresVectorTileSource`'s, asserted by `GeoAssets.Bench.Render.Tests`) plus the endpoint's gzip; results in `docs/perf/render-baseline.md`.

### As built — MapLibre render mode (XD01-435)

`apps/GeoAssets.Shared` (`MapRenderMode.MapLibre`; Leaflet stays the default, so MAUI is unchanged):

- **Dispatch**: `MapInteropService` in MapLibre mode imports `wwwroot/js/geoassets.maplibre.js` (an ES module setting `window.GeoAssetsMapLibre`) before its first call and sends every `IMapInterop`/`IMapSelectionInterop` call to `GeoAssetsMapLibre.<same function>` with the same arguments; the Leaflet modes still call `GeoAssets.*` and never load it. The module loads MapLibre GL JS 5.24.0, terra-draw 1.37.0 and terra-draw-maplibre-gl-adapter 1.5.0 from unpkg (exact versions, SRI) on its first `initializeMap`, so neither `index.html` changes and a Leaflet user downloads nothing. The JS→.NET callbacks are `MapContainer`'s, unchanged. Zooms cross the contract in Leaflet's 256 px scale (MapLibre zoom + 1).
- **Tiles**: `MapInterop:MapLibre:StyleUrl` (default `tiles/style.json`, relative to `GeoAssetsServer:BaseUrl` — the gateway, via `ApiScopeRoutes`) is merged over an OpenStreetMap basemap, its layers below the providers' features. `transformRequest` adds `Authorization: Bearer` to every request under the style's directory only, with the latest answer of `MapContainer.GetTileAccessFromJs` (`IMapTileAccessProvider`, the same token source and scopes as the WMS layers): read per request, refreshed a minute before it expires, after a 401 on `style.json` and after a 401 on a tile (the tiles refused are asked again with the new token; at most one refresh per 10 s for a server that refuses every token).
- **`{v}`**: `MapTileStyleRefresher` (`TimeProvider`) calls `GeoAssetsMapLibre.refreshTileStyle` `WriteRefreshDelay` (1.5 s, debounced) after the provider's `FeatureAdded`/`FeatureUpdated`/`FeatureDeleted`/`CollectionChanged` and every `StyleRefreshInterval` (1 min; `0` = only after writes). The module re-reads `style.json` (`cache: no-cache` — the browser revalidates with its `ETag`, a `304` when nothing moved); a new `{v}` with the same sources and layers only re-points the sources' tile URLs (`setTiles`: the old tiles stay drawn until their replacements arrive — no reload, no clear); a changed `{style}` replaces the tile layers.
- **Interaction**: click, hover (name tooltip, a text node), context menu, snapping candidates and `panToFeature` of a tile-only feature are `queryRenderedFeatures` over the feature and tile layers (the tiles' promoted `id`); feature states and the highlight are `match` expressions on the layers' paint (colour, opacity, width), layer visibility and zoom ranges are filters/visibility. terra-draw draws points, lines and polygons (one shape per `enableDraw`, snapped to rendered vertices within 15 px, in the snap scope), the box (rectangle) and fence (polygon) selection tools, and edits a feature the providers rendered (double-click → select mode → `OnFeatureEditedFromJs`).
- **Degrades** (documented on `MapLibreOptions`, logged once, never thrown): the kernel's own WMS (EPSG:4326 only) is not drawn and other WMS servers are asked on EPSG:3857; icon styles are circles; reference layers have no labels; a multi-geometry is not editable; another provider's features are drawn over the kernel's tiles (the kernel's own no longer twice — XD01-436 below). MAUI's Content-Security-Policy (no gateway `connect-src`, no `blob:` workers) blocked this mode there until XD01-460 (below).

### As built — hybrid LOD renderer & editing coexistence (XD01-436)

`apps/GeoAssets.Shared/Services/Rendering/HybridLodMapLayerRenderer.cs`, registered by `AddProviderMapLayerRenderers`; `ProviderPoolPanel.razor` and `MapContainer.razor.cs` are unchanged:

- **Which entries**: a provider declaring `HybridLod` — `RestAssetProvider` now declares `DefaultVectorCapabilities | VectorTiles | HybridLod` (a GeoAssets server serves `/tiles`) and names its server through the new Core contract `IRemoteAssetProvider.BaseAddress` — whose base address has the scheme, host and port of the map's tile style (`MapInterop:MapLibre:StyleUrl` under the gateway), in `MapRenderMode.MapLibre`, or in a Leaflet mode with `MapInterop:LeafletTileSplit` (off by default — MAUI leaves it off and draws as before; on in the Web's `appsettings.json`), and only when the host registers `IMapTileLayerInterop` (the Web: `MapInteropService`). Anything else it declines and `VectorFeatureMapLayerRenderer` draws. While the style can't be read (`showTileLayers` answers null) it draws as the vector renderer does, and asks again at the next whole-layer render.
- **Chain order**: `IProviderMapLayerRenderer.Precedence` (a default interface member, `MapLayerRendererPrecedence.Default` = 0); the hybrid renderer declares `Refining` (100) and `ProviderMapLayerRendererChain` asks by precedence, highest first, ties in registration order — so it wins over the vector renderer for the kernel whatever the registration order (it is registered last).
- **MapLibre — tiles are the display**: a kernel feature nobody is editing is never fetched or drawn as GeoJSON, at any zoom: it is its tile's (raster, aggregate or vector tier), clicked, hovered and context-menued through the tiles. The GeoJSON overlay holds only the *selected* feature (`IFeatureSelectionState`, read by id through `IAssetProvider.GetById` — the catalog is never enumerated) and the features this client *wrote*; the tile copy of each, and of each feature it deleted, is filtered out of the vector tile layers by the tiles' promoted `id` (`setHiddenTileFeatures`; also out of `queryRenderedFeatures`, so neither clicked nor snapped). A written/deleted feature stays so until a re-read of the style that *started after the write* reports a `{v}` other than the last one read before it; `refreshTileStyle` answers a swapped `{v}` only once its tiles reloaded (a tile source's `sourcedata`, then `idle`; 10 s at most), and the renderer then shows the tile copy again *before* removing the overlay, unless the feature is still selected. A viewport pass draws only the overlay again (so the pass keeps it); a pan never clears the map. A double-click on a tile-only feature selects it and edits its overlay once it arrives; `panToFeature` of an off-screen tile-only feature waits for its overlay (5 s).
- **Snapping**: an overlay feature snaps to its own geometry; a kernel feature to the MVT features rendered at the current zoom — the vector tier's zooms (interaction zoom); below it nothing on the tiles is snappable — keeping only the vertices inside the tile MapLibre read each from (`_z/_x/_y`), so a tile's clipped ends are no snap target.
- **The interim Leaflet split** (`geoassets.js`): `showTileLayers` reads the style with the bearer token (`GetTileAccessFromJs` for the style's URL) and adds one `L.TileLayer` of the raster source over the raster tier's tile zooms (Leaflet's 256 px zoom is the tile zoom), each tile fetched with `Authorization: Bearer` and shown as an object URL (the WMS layers' `createTile`) — the token is never in a URL; a 401 asks a new token once and retries. The renderer draws no feature at those zooms (only the selected and written ones, over a raster that can't hide one) and draws the features exactly as the vector renderer does at every other zoom; a style without a raster tier (the default policy) adds no layer, so the features stay at every zoom. `{v}` is followed by `MapTileStyleRefresher` while the layer is shown (Leaflet `refreshTileStyle`: the new layer goes on top, the old one comes off once the new one loaded). Known limit: one threshold for the set — a type whose own `Lod:Layers` override is vector inside the raster run shows there only in MapLibre mode.
- **Distributor silos**: since XD01-484 the same renderer also draws a Rest entry of a silo from that silo's own style, each style on its own — see [below](#as-built--distributor-silo-entries-from-their-own-tiles-xd01-484).
- **Verified headless** (Chrome + SwiftShader against a fake kernel): MapLibre raster → vector swap across the threshold (PNG at Leaflet zoom 13, MVT and no PNG at 15), the edit overlay hiding the tile copy and the tile copy back after the `{v}` swap (resolved after the delayed v2 tiles were served), snapping to the MVT vertex at vector zoom (and not at raster zoom, nor to a hidden copy), no full-map clear while panning; Leaflet raster tiles at 12–13, none at 14 with the features drawn, bearer on every PNG request, a `{v}` swap, the 401 retry, and no PNG/no layer without a raster tier.

### As built — single native GDAL boundary (XD01-437)

`providers/GeoAssets.Provider.Gdal` (namespace `GeoAssets.Provider.Gdal`) replaces `GeoAssets.Provider.FileGeodatabase` (retired; its export moved here unchanged, tests in `tests/GeoAssets.Provider.Gdal.Tests`) and is the only project with a `MaxRev.Gdal.*` package (Core + the macOS/Linux Minimal runtimes, GDAL 3.13.3). It is built as a drop-in plugin (`EnableDynamicLoading`, `GeoAssets.Core` referenced `Private=false`/`ExcludeAssets=runtime;native`).

- **`GdalNativeInitializer.EnsureInitialized()`** is the one `GdalBase.ConfigureAll()` call in the repository (`GdalNativeBoundaryTests`: no other `MaxRev.Gdal` package reference, no `GdalBase` in any other source, `ConfigureAll` only in this file). It first claims the native library `gdal` for its own assembly in **`NativeLibraryOwnership`** (`GeoAssets.Core.Plugins`, one registry per process since every load context shares Core), then configures under a lock; concurrent first calls wait, later calls return at once (`ConfigurationCount` stays 1). A second managed copy of the plugin — static plus directory-loaded, or two plugin folders — gets `NativeLibraryOwnershipException` before it loads GDAL's bindings at all. A platform without the native runtime gets `GdalNativeUnavailableException`, the same one on every later call. It records `InitialProjSearchPaths` (where `proj.db` is) and `NativeVersion`.
- **Module `gdal-cloud-native`** (`GdalCloudNativePluginModule`, `SupportedHosts = Server | MobileDesktop`, no `IProviderPlugin`). Configuration `GeoAssets:Gdal:PMTiles:{id}:Path` and `GeoAssets:Gdal:Cog:{id}:Path` (`GdalPluginOptions`; an id is a `TileKeySegment`, a local file must exist, a COG may be a `/vsi…` path; bad entries fail the startup, D7). Everywhere it registers a **keyed** `IVectorTileSource` per archive (`PMTilesVectorTileSource`, pure .NET). Where `GdalNativeRuntime.IsSupportedPlatform` holds (macOS/Linux, x64/arm64) it also registers `IFileGeodatabaseExportService`, `IVectorFileReader`, `IVectorFileWriter` (XD01-466), `IVectorTileArchiveWriter` (XD01-472) and a keyed `IRasterTileSource` per COG (`CogRasterTileSource`). Elsewhere (iOS, Android, Windows, Mac Catalyst) those are left out, and a configured COG fails the startup. Keyed sources never replace a host's unkeyed ones, so the kernel's PostGIS/Skia tiles are unaffected. Registering runs no native code.
- **PMTiles v3** (`PMTiles/`; moved to `GeoAssets.Provider.PMTiles` by XD01-438, which this plugin references): 127-byte header, varint directories (delta tile ids, run lengths, lengths, `offset + 1`/contiguous offsets), Hilbert tile ids (`PMTilesTileId`), root and up to 3 nested leaf levels (64 leaf directories cached), gzip/Brotli/none internal compression (Zstandard refused with `PMTilesFormatException`), positional reads (`RandomAccess`) of at most 64 MiB per section and 16 MiB per tile. A tile is served as stored, with `ContentEncoding` = the archive's tile compression (`gzip`/`br`/`zstd`; an unknown one is sniffed) when the layer set covers the metadata's `vector_layers`. Otherwise it is decompressed, cut to the requested MVT layers (`MvtLayerFilter`, byte-for-byte per layer) and recompressed. A tile it doesn't have, or one with none of the requested layers, is empty. Archive features are not tenant-scoped.
- **COG** (`CogRasterTileSource`): per tile, `gdalwarp` to the tile's EPSG:3857 envelope, 256 × 256, bilinear, `-dstalpha`, then PNG through `/vsimem/`. A non-8-bit raster is stretched by its bands' min/max (computed once); a paletted one is expanded to RGBA. Empty when the layer set lacks its id or every alpha pixel is 0. One dataset per request. GDAL errors become `InvalidDataException`.
- **FlatGeobuf / GeoParquet** (`OgrVectorFileReader : IVectorFileReader`, new Core contracts in `GeoAssets.Core.VectorFiles`): OGR drivers `FlatGeobuf` and `Parquet`, **both present in the shipped Minimal runtime** (it bundles Arrow/Parquet). Pages of at most 10,000 features (`VectorFileReadRequest`, default 1,000, `SetNextByIndex`), in file order (a spatially indexed FlatGeobuf is Hilbert-sorted), reprojected to EPSG:4326 longitude-first, `name`/`id` fields mapped, every field as text. A missing driver or runtime is `VectorFileFormatUnavailableException` at use, never at startup. Writers (XD01-466): `OgrVectorFileWriter : IVectorFileWriter` streams an `IAsyncEnumerable<GeoFeature>` into a FlatGeobuf (`SPATIAL_INDEX=YES`, so every feature needs a geometry) or GeoParquet file (row groups of `VectorFileWriteRequest.BatchSize`, default 1,000) at a path (built under a temporary name, moved into place only when complete) or onto a stream: one layer in EPSG:4326 longitude-first, text columns `id`, `name` and the attributes — declared up front (`VectorFileWriteRequest.Attributes`, one pass) or learned by spooling the input to an NDJSON file on disk first (both formats fix their columns before the first row), never the whole input in memory; read back by `OgrVectorFileReader` with the same geometry, id, name and attributes. Its one host surface is the network import CLI's `plan --export flatgeobuf|geoparquet` (`features.fgb`/`features.parquet` next to `features.ndjson`). No COG *writer* yet (no raster catalog to export from).
- **PMTiles export** (XD01-472): `OgrPMTilesArchiveWriter : IVectorTileArchiveWriter` (Core contracts `IVectorTileArchiveWriter`, `VectorTileArchiveWriteRequest`/`Result`, `VectorTileArchiveUnavailableException` in `GeoAssets.Core.VectorFiles`) streams an `IAsyncEnumerable<GeoFeature>` into a PMTiles v3 archive of MVT through OGR's `PMTiles` driver, **which the shipped Minimal runtime can create** (`DCAP_CREATE=YES`; it tiles with GDAL's MVT writer into a temporary `<archive>.tmp.mbtiles` and assembles the archive, gzip tiles and `vector_layers` metadata, on close). The request: zooms `MinZoom`…`MaxZoom` (default 0–14, at most 22), the MVT layer of each asset type id (`LayerNames`, else the id itself; `features` for a blank one), the attributes (all by default — tags are per feature, so one pass without spooling), and the driver's `EXTENT` (power of two, default 4096), `BUFFER` (default 80) and `SIMPLIFICATION`/`SIMPLIFICATION_MAX_ZOOM`. Each feature's OGR FID is its 1-based position in the input, which GDAL's MVT writer writes as the **MVT feature id**: unique across the archive and the same in every tile and zoom, so offline packs join a feature's pieces by it (XD01-463); the `GeoFeature.Id` travels in the `id` tag, the name in `name`, the attributes as text tags (`id`/`name` keys in any case left to those two). A feature without geometry is skipped and counted (`FeaturesSkipped`); an input with nothing to tile fails with `InvalidDataException` before the driver is reached (GDAL can't close an archive without tiles, and the OGR bindings would raise that error on the next call). The archive is built under a temporary name and moved into place (or copied onto a stream) only once complete; a failed or cancelled write deletes it and the driver's MBTiles file. GDAL's per-tile limits apply as they are (`MAX_SIZE` 500 KB, `MAX_FEATURES` 200,000; past them the driver simplifies that tile and then leaves features out of it) — not exposed yet. Read back by `PMTilesVectorTileSource`/`PMTilesArchive` and accepted by `PMTilesPackStorage`. Its one host surface is the network import CLI's `plan --export pmtiles [--min-zoom z] [--max-zoom z]` (`features.pmtiles`, one layer per asset class name).
- **Loading model per host**:
  - **GeoAssets.Server**: directory plugin only, never a static reference (`GdalNativeBoundaryTests`). Not listed as a `<ProviderPlugin>` by XD01-437; since XD01-459 it is, and its keyed sources are served under `/tiles/sources/` (below).
  - **GeoAssets.FieldService.Server**: static reference + `AddGeoAssetsFileGeodatabaseExport()`, and no plugin directory.
  - **tools/GeoAssets.Tools.NetworkImport**: static, through `GeoAssets.Ingestion.Proj` and, since XD01-466, directly (`plan --export` composes `OgrVectorFileWriter` and, since XD01-472, `OgrPMTilesArchiveWriter`). Its `GdalEnvironment` now calls `GdalNativeInitializer` and keeps only its own PROJ search-path prepending (base paths = `InitialProjSearchPaths`). It has no MaxRev package reference of its own.
  - **GeoAssets.MAUI**: not in its static plugin set (no native runtime for iOS/Android). Its offline PMTiles packs come from the GDAL-free `GeoAssets.Provider.PMTiles` instead (XD01-438, below).
- **Proof in a PluginLoadContext**: `tests/GeoAssets.Provider.Gdal.PluginLoading.Tests` packages the plugin with `build/GeoAssets.ProviderPlugins.targets` (the drop-in checks pass) into a host with no static copy, and loads it through `AddProviderPluginsFromDirectory`. It then asserts that:
  - `MaxRev.Gdal.Core` is loaded only in the plugin's context;
  - 16 concurrent first uses through the Core `IVectorFileReader` give `ConfigurationCount == 1`;
  - `libgdal_wrap` was loaded by the context's `LoadUnmanagedDll` from the plugin folder (new `PluginLoadContext.LoadedNativeLibraries`);
  - the export works across the boundary;
  - a second `PluginLoadContext` copy is refused without loading GDAL.

  Skipped, with the reason, where no native runtime ships.

### As built — MAUI offline PMTiles packs (XD01-438)

`providers/GeoAssets.Provider.PMTiles` (namespace `GeoAssets.Provider.PMTiles`, tests in `tests/GeoAssets.Provider.PMTiles.Tests`; MAUI's plain-.NET parts in `tests/GeoAssets.MAUI.Tests`):

- **Where the reader lives**: XD01-437's pure .NET PMTiles v3 reader (`PMTilesArchive`, `PMTilesVectorTileSource`, directories, Hilbert ids, codecs, `MvtLayerFilter`) moved unchanged, its tests with it, into this GDAL-free assembly — the only one that reads PMTiles. `GeoAssets.Provider.Gdal` references it for its keyed `PMTilesVectorTileSource` (so `gdal-cloud-native` and `GeoAssets:Gdal:PMTiles` are unchanged) and carries its assembly in the plugin folder. Chosen over a Core-level reader because the reader is a format, not a shared contract (D3: Core holds what crosses load contexts), and over keeping it in the Gdal plugin because MAUI can't take that plugin (MaxRev has no iOS/Android runtime) and a second copy would break the one-reader rule. It references `GeoAssets.Core` with `Private=false`/`ExcludeAssets=runtime;native`, like a drop-in, so the Gdal plugin folder still passes the shared-contract check; no `MaxRev.Gdal.*` reaches MAUI (`GdalNativeBoundaryTests` unchanged and green).
- **Module `pmtiles`** (`PMTilesProviderPluginModule`, `SupportedHosts = MobileDesktop | Server`, reads no configuration) registers `PMTilesPackProviderPlugin` (`AddGeoAssetsPMTilesPacks`). MAUI adds it to its `StaticAssemblyPluginSource` (`Add<…>()`, trimming-safe), so the connect dialog offers *Offline map pack (PMTiles)*; the browser skips it.
- **Picking** (Track 1C): the plugin's `pack` field is a `BinaryFile` with `Accept: ".pmtiles"` and the new `ProviderConfigField.PathOnly`. `ProviderConfigForm` then calls `INativeFilePicker.PickBinaryFileAsync([".pmtiles"], NativeFilePickContent.PathOnly)` (new Core enum; default `Bytes`, as before) and stores only `pack_name`/`pack_path` — a multi-gigabyte pack is never read into memory or base64'd into the configuration. The connect dialog checks a required field with `ProviderConfigField.IsProvidedIn` (a path-only file by its path). `MauiNativeFilePicker`'s filters are `NativeFilePickerFileTypes` (plain .NET, unit-tested): Mac Catalyst now has an entry (UTTypes, like iOS — before, a Mac Catalyst pick found no filter for its platform), `.pmtiles` is `application/vnd.pmtiles` + `application/octet-stream` on Android and `public.data` on Apple (no system UTType exists).
- **Storage / import**: `PMTilesPackStorage` (MAUI: `AddPMTilesPackStorage(<AppDataDirectory>/offline-packs)`). On connect the plugin validates the picked file (`PMTilesPack.OpenAsync`: PMTiles v3, MVT or undeclared tiles, uncompressed/gzip/Brotli — raster or Zstandard packs are refused with the file's name), then streams it in 1 MiB blocks to `<id>.pmtiles` through a `.partial` file renamed when complete (nothing left on failure or cancel); `<id>` is 16 hex digits of the SHA-256 of the first 16 KiB and the length, so the same pack is never copied twice. `pack_path` is set to the stored copy, which the pool entry's reconnect values and the boot loader's auto-boot reopen offline. Without a storage (a server) the pack is read where it is. Copying the file rather than its tiles row by row keeps import time and space linear in one sequential copy, whatever the pack's size; the picked file's own path can't be kept because iOS/Android hand the app a temporary copy.
- **Read-through `SqliteLocalVectorTileCache`**: it now also implements Core's `ITileCache` (MAUI registers the one singleton as both). `PMTilesPackTiles` looks every pack tile up there first — key `tile/offline-pack/pmtiles/pmtiles/{pack id}/{z}/{x}/{y}.mvt` — and on a miss reads the pack (one directory lookup, one positional read) and caches the tile as stored (bytes, media type, encoding; an absent tile as empty, so its directories aren't walked again). Rows sit in the same SQLCipher table as the z/x/y basemap entries (new nullable `ContentType`/`ContentEncoding` columns, added by sqlite-net's additive migration), whose keys never collide. Bounded: past 20,000 `tile/…` rows (checked every 256 writes) the oldest written are deleted; `RemoveAsync(range)` evicts a range's `tile/…` rows.
- **To the map in Leaflet mode**: MAUI defaults to Leaflet (MapLibre was Web-only until XD01-460, which draws a pack from its tiles instead), which can't draw vector tiles, so a pack is an `IAssetProvider` (`PMTilesPackAssetProvider`, `VectorFeatures` only, read-only — writes ignored, no events) drawn by the existing `VectorFeatureMapLayerRenderer`. A viewport read (`GetInBoundsJsonAsync(ViewportQuery)`) decodes the tiles under the padded view at the zoom MapLibre would read — Leaflet zoom − 1, clamped to the pack's zooms; none below its lowest — inside the pack's bounds only, stepping a zoom down while more than 64 tiles cover it, at most 10,000 features (`MvtTileDecoder`, MVT 2.1; `MvtFeatureProjector`: tile units → EPSG:3857 envelope → EPSG:4326, 7 decimals; points in a tile's buffer dropped; ring winding decides shells and holes; asset type `Point`/`Line`/`Area` by geometry; properties = the tags plus `mvt:layer`/`mvt:id`). Feature ids are `pmtiles:{pack id}:{z}/{x}/{y}:{layer}:{n}`, stable across reads, so the viewport diff keeps them (a feature with an MVT id: see XD01-463 below). On connect it reads an overview (the whole pack at the highest zoom of at most 16 tiles), so the map fits to the pack. `GetAll`/`GetById`/search/spatial queries answer the last read — the pack is never enumerated. Raster packs: see XD01-465 below.
- **Pieces joined across tiles (XD01-463)**: `PMTilesPackFeatureMerger` turns a read's pieces of one feature back into one `GeoFeature`, so no polygon outline runs along a tile seam and no feature is drawn once per tile. Identity is the MVT feature id within its layer name and geometry type (MVT 2.1 §4.2; an `id` tag is only a property); the joined feature is `pmtiles:{pack id}:{z}:{point|line|polygon}:{mvt id}:{layer}`, the same whichever tiles a read covers. A feature without an id, or whose id a tile's layer repeats (some tilers give merged features id 0), keeps the per-tile behaviour and ids above. A piece whose envelope covers all the others' is the whole feature (a tile only clips away what lies beyond its box, which another piece would reach), so a small polygon or short line across a seam is that piece, no overlay. Otherwise pieces are joined in the read's tile grid, where every tile's vertices sit on one exact `1/extent` grid, not in EPSG:4326, and placed on the map once: polygons by `UnaryUnionNG` with that grid as fixed precision model (snap-rounding; the pieces overlap by twice the tile buffer, so each piece's clip edges lie inside its neighbour and dissolve without slivers), lines cut to their own tile without the buffer, their seam ends welded within 2 tile units and merged end to end (`LineMerger`), points de-duplicated. The 10,000 bound counts decoded pieces, before joining (it bounds decoding and joining alike), so a read answers at most 10,000 features, fewer when features span tiles; decoding and joining run on the thread pool (`Task.Run`), not on the caller's UI thread. Cost, 64-tile viewport (z14, tiles from the cache, interleaved old/new runs on a 10-core dev Mac under heavy load, so the ratios count rather than the times): `ReadAsync` median 26 → 47 ms for building/road-heavy content (7,509 pieces → 6,320 features), 9 → 46 ms with 150 large multi-tile polygons (4,489 → 2,950), 19 → 99 ms dense (10,000 decoded → 6,807); the map's JSON read (`GetInBoundsJsonAsync`, serialization included) 134 → 168, 27 → 50 and 61 → 126 ms. The union of large multi-tile polygons is most of the added time. Not run on a device.
- **Known limits**: a line or polygon without an MVT id (or with an id its tile repeats) is still drawn as one piece per tile, buffer included (a polygon's outline shows at tile seams); Leaflet draws every decoded feature as SVG/canvas, so a dense pack is capped by the 10,000-feature read rather than tiled; styling is the three default asset types' colours; a stored pack is listed and deleted in MAUI's *Offline maps* panel since XD01-464 (below).
- **Not verified on a device**: the iOS/Android/Mac Catalyst pickers' path-only results (readable temporary copies) and the type filters, the import into app data, and SQLCipher's handling of the new columns were only build-verified for `net10.0-ios`/`net10.0-maccatalyst` (and `net10.0-android` with `/warnaserror`); the logic is tested on .NET (`GeoAssets.MAUI.Tests` links `NativeFilePickerFileTypes` and `SqliteLocalVectorTileCache` over plain SQLite).


### As built — raster offline PMTiles packs (XD01-465)

`providers/GeoAssets.Provider.PMTiles` (still GDAL-free), `core/GeoAssets.Core` (the contract), `apps/GeoAssets.Shared`
(renderer, interop, JS) and `apps/GeoAssets.MAUI` (composition):

- **Reader**: `PMTilesRasterTileSource : IRasterTileSource` over a PMTiles v3 archive of PNG, JPEG or WebP tiles
  (`PMTilesRasterImages`: media types `image/png`/`image/jpeg`/`image/webp`, file signatures). A tile is one directory
  lookup and one positional read, answered as stored (gzip/Brotli-stored images decompressed), whatever its pixel size;
  an absent tile is empty; a tile whose bytes aren't the declared image, a truncated archive, a bad header, a non-raster
  archive (also AVIF) or Zstandard tiles are refused with `PMTilesFormatException`. No image is decoded. Opened from a
  path (owned) or over an already open `PMTilesArchive` (not owned).
- **Packs**: `PMTilesPack` accepts raster packs (same validation, plus zooms a map can show) and records what it holds —
  `TileType` and `Kind` (`PMTilesPackKind.Vector`/`Raster`; an undeclared type is still read as vector).
  `PMTilesPackStorage` streams raster packs exactly as vector ones. The `pmtiles` plugin connects a raster pack as
  `PMTilesRasterPackAssetProvider`: featureless, read-only, `RasterTiles` only, implementing Core's new
  `ILocalRasterTileProvider` (`IRasterTileSource RasterTiles` + `LocalRasterTileLayer RasterTileLayer`: layer set, media
  type, the pack's zooms clamped to 0–24, its bounds clamped to Web Mercator, or none). A vector pack connects as before.
  Raster tiles don't go through the host's `ITileCache`: the pack already is the on-device store, and copying its images
  into the 20,000-row SQLCipher table would double the space and crowd out the vector packs' entries.
- **Size guardrail**: a pack larger than `PMTilesPackStorage.LargePackBytes` (MAUI: `OfflinePacks:LargePackWarningMegabytes`,
  1024 by default; `AddPMTilesPackStorage(directory, largePackBytes)`) is validated but not copied:
  `PMTilesPackSizeConfirmationException` says how large it is and what importing costs (*"'x.pmtiles' is a large offline
  map pack (3.4 GB). Importing it copies it onto this device: it uses 3.4 GB of storage and can take several minutes, so
  keep the app open until it is done. Press Connect again to import it."*), the plugin keeps the pack's id under
  `pack_confirmed_large` and shows the message in the connect dialog, and the next Connect with the same file imports it.
  A pack already stored is never asked about again. It applies to vector packs too (the cost is the same copy).
- **To the map**: `LocalRasterTileMapLayerRenderer` (Default precedence) takes a provider declaring `RasterTiles` that is
  an `ILocalRasterTileProvider` (through the decorator chain), only when the host registers `IMapLocalTileLayerInterop`
  — MAUI does (`MapInteropService`); the Web doesn't, so it draws none (and the Web composition never discovers
  `pmtiles`: Browser host). It adds the entry's tile layer and, the first time an entry is drawn on a map, fits the map
  to the pack's bounds. `MapInteropService` hands JS a `DotNetObjectReference<LocalRasterTileReader>` per layer (released
  on remove, on `DestroyMapAsync` of its map and with the service). `geoassets.js`'s `addLocalRasterLayer` is an
  `L.TileLayer` whose `createTile` calls `GetTileFromJs(z, x, y)` (the image bytes, as a `Uint8Array`) and shows them as a
  `blob:` object URL (revoked once loaded or when the tile is discarded; an empty tile is a transparent `data:` GIF). It
  is a basemap: tile pane, z-index 0, with the OpenStreetMap layer moved to -1, so it covers OSM inside its bounds and
  stays below WMS and the kernel's raster tiles (z-index 1) and every feature; Leaflet scales the pack's highest zoom
  up past it and draws nothing below its lowest. No request leaves the device, and MAUI's CSP is unchanged
  (`img-src` already allows `blob:` and `data:`).
- **Not verified on a device**: the MAUI app was built for `net10.0-maccatalyst`/`net10.0-ios` but not run; the JS layer
  was syntax-checked, not exercised in a WebView.

### As built — managing offline packs in MAUI (XD01-464)

`core/GeoAssets.Core` (the contracts), `providers/GeoAssets.Provider.PMTiles` (storage and catalog), `apps/GeoAssets.Shared`
(the panel) and `apps/GeoAssets.MAUI` (composition, menu item, cache eviction):

- **Storage**: an import that copies a pack records the picked file's name and the import time (the host's
  `TimeProvider`, new optional `PMTilesPackStorage` constructor argument) in `offline-packs/pack-info/<id>.json`, best
  effort, never overwritten when the same pack is picked again. `ListAsync` answers every `<id>.pmtiles` (16 hex digits;
  `.partial` files and other names aren't packs) as `PMTilesStoredPack` — id, path, recorded file name, size, import time
  (else the file's last write) and the 127-byte header read alone (`null` for a damaged file, which stays deletable),
  newest first; `GetUsedBytesAsync` sums them; `Delete(id)` removes the file and its record. `PathOf`/`Delete` refuse
  anything but a pack id (`IsPackId`), so no path leaves the folder.
- **Open readers**: `PMTilesArchive` (and `PMTilesPack.ComputeIdAsync`) open the file with
  `FileShare.Read | FileShare.Delete`, so a pack can be deleted while open on every MAUI platform (Windows included);
  the open handle keeps reading the deleted file until disposed, a positional read under way when it is disposed
  completes, a later one throws `ObjectDisposedException`.
- **Catalog** (Core `IOfflineMapPackCatalog`: `ListAsync` → `OfflineMapPackListing` of `OfflineMapPack` + total bytes;
  `DeleteAsync(id, removeFromMap)` → `OfflineMapPackDeletion`), implemented by `PMTilesOfflinePackCatalog` and registered
  (scoped) by `AddPMTilesPackStorage`. A pack is drawn by a pool entry whose provider, through the decorator chain, is a
  `PMTilesPackAssetProvider`/`PMTilesRasterPackAssetProvider` over the stored file, or a `pmtiles` entry whose
  `pack_path` is that file. Its display name is the first such entry's name, else the picked file's name, else its id;
  kind, bounds and zooms come from the header. Deleting refuses a pack the active entry draws
  (`InUseByActiveEntry`, nothing changed — the pool keeps its active entry). Otherwise, for each drawing entry, it awaits
  the caller's `removeFromMap` on the caller's context (`ConfigureAwait(true)`: the map and the pool are the UI's), removes
  it from the pool and disposes its concrete provider (closing the pack); then it deletes the file and record, and
  evicts the pack's tiles through Core's new narrow `ITileLayerVersionEviction` (`RemoveLayerVersionAsync(scope,
  layerSetId, layerVersion)` over `TileCacheKey.LayerVersionPrefix`; for a pack `tile/offline-pack/pmtiles/pmtiles/{id}/`).
  `SqliteLocalVectorTileCache` implements it with an exact prefix match (`substr`, not `LIKE`, since `_` is a valid key
  character), leaving other packs' rows and the z/x/y basemap rows; MAUI registers it. A raster pack has no cached
  tiles. The pool isn't persisted on MAUI (no `IBootLoader`/`IProjectSessionService` there), so the entry's removal is
  the whole disconnection.
- **UI**: `OfflinePacksPanel` (`.razor` + `.razor.cs` in `GeoAssets.Shared/Components/OfflinePacks/`, host-agnostic; needs
  the catalog) lists each pack's name, kind (map features / basemap / damaged file), size, date added, zoom levels, area
  (south-west → north-east, latitude first) and the collections drawing it, with the total storage; delete is behind
  `ConfirmDialog`, takes the drawing collections off the map through their `IProviderMapLayerRenderer` (as the
  Collections panel does), and is disabled with a hint for the active collection's pack. It reloads on
  `IProviderPool.Changed`. Styling is Bootstrap's list group and badge with the Catppuccin tokens (`geoassets.css`,
  *Offline maps panel*), so it follows both themes. Text is in `en`/`es`/`pt` (`offlinePacks.*`). MAUI reaches it from the
  left nav through `OfflinePacksMenuItem` (`Offline maps`, after Collections), which lives in the MAUI assembly — now
  passed to `AddGeoAssetsNavigation` — so the Web, which stores no packs, has no such item.
- **Not verified on a device**: built for `net10.0-ios`/`net10.0-maccatalyst`/`net10.0-android` but not run; the panel is
  covered by bUnit, the deletion end to end over plain SQLite in `GeoAssets.MAUI.Tests`. MAUI's localizer is still the
  key-echoing `NoOpJsonStringLocalizer` (XD01-24), so on a device the panel shows its keys, like every other shared
  panel there.

### As built — MapLibre in MAUI (XD01-460)

`apps/GeoAssets.MAUI` (composition, host page, bundled libraries), `apps/GeoAssets.Shared` (interop, renderer, JS) and
`core/GeoAssets.Core` (the contract). `MapInterop:RenderMode = MapLibre` now works in MAUI; **Leaflet stays the default**
and MAUI's default composition is unchanged — `AddMauiMapLibreMode` (one call in `MauiProgram.AddAssetsAndMap`) adds only
`MauiHostPage.Unchanged` in a Leaflet mode, so the bundled `index.html` is served byte for byte, no option changes and no
renderer changes.

- **Content-Security-Policy**: `wwwroot/index.html` is not edited. In MapLibre mode `HostPageBlazorWebView` (the page's
  `BlazorWebView`, overriding `CreateFileProvider`) serves it through `HostPageFileProvider`, rewritten once by
  `MapLibreHostPage.WidenContentSecurityPolicy`, which adds exactly two things: `worker-src blob:` (MapLibre's worker
  runs from a `blob:` URL; without the directive a worker falls back to `script-src`, which has no `blob:`) and the tile
  style's origin — `GeoAssetsServer:BaseUrl`'s, or an absolute `MapInterop:MapLibre:StyleUrl`'s — in `connect-src`
  (`style.json` and the vector and raster tiles are `fetch`ed with the bearer header; nothing is an `<img>`). No script,
  style or image origin is added; `'unsafe-eval'` stays only because Leaflet/Blazor's page already had it — MapLibre
  doesn't need it (checked headless without it).
- **Libraries, bundled**: `wwwroot/lib/maplibre/` holds MapLibre GL JS 5.24.0's CSP build (`maplibre-gl-csp.js` +
  `maplibre-gl-csp-worker.js`; BSD-3-Clause), its stylesheet, terra-draw 1.37.0 and terra-draw-maplibre-gl-adapter 1.5.0
  (MIT), at their unpkg paths, with their licences. `MapInterop:MapLibre:LibraryBaseUrl` (MAUI defaults it to
  `lib/maplibre/`; null — the Web — keeps the CDN) makes `geoassets.maplibre.js` load `LOCAL_LIBRARIES` from there with
  SRI, read the worker with an SRI-checked `fetch` into a `blob:` URL and `setWorkerUrl` it. The CSP build is the one
  MapLibre ships for strict CSPs, and the default `maplibre-gl.js` carries an `/* eslint-disable */` header the oracle
  refuses. Bundled because an offline start-up needs them; `node --test` checks every bundled file's SHA-384 against its pin.
- **Kernel tiles**: MapLibre mode also registers `MapInteropService` as `IMapTileLayerInterop`, so the kernel's REST entry
  is drawn from `/tiles` by `HybridLodMapLayerRenderer` (as on the Web) with `MsalMapTileAccessProvider`'s token.
- **Offline packs, no network**: a raster pack (XD01-465) is now drawn in MapLibre mode too —
  `GeoAssetsMapLibre.addLocalRasterLayer`, a `raster` source above OpenStreetMap and under every other layer. A vector
  pack is drawn from its tiles: `PMTilesPackAssetProvider` implements Core's new `ILocalVectorTileProvider`
  (`IVectorTileSource VectorTiles` — through `PMTilesPackTiles`, i.e. the host's `ITileCache` = `SqliteLocalVectorTileCache`,
  answered uncompressed — and `LocalVectorTileLayer VectorTileLayer`: the pack's zooms clamped to 0–24, bounds clamped to
  Web Mercator, `vector_layers`), and `LocalVectorTileMapLayerRenderer` (`Refining`, before the vector renderer) draws it
  through `IMapLocalVectorTileLayerInterop`, which MAUI registers only in MapLibre mode — elsewhere the pack's features
  are drawn as before. Both readers (`LocalRasterTileReader`, `LocalVectorTileReader` — gzip inflated, at most 16 MiB) go
  to JS as `DotNetObjectReference`s; `maplibregl.addProtocol('geoassets-pack', …)` answers
  `geoassets-pack://{key}/{z}/{x}/{y}` from them (an absent raster tile = a transparent GIF). MapLibre asks only the
  tiles of the view inside the pack's bounds and zooms (overzooming past its highest). Vector layers are found in the
  metadata and in the tiles themselves (`mvtLayerNames`), drawn in the Leaflet defaults' colours of
  `AssetType.Point`/`Line`/`Area`.
- **Long press**: `MapLibreOptions.LongPressContextMenu` (MAUI: on) opens a feature's context menu after 500 ms held
  within 10 px — WKWebView (iOS, Mac Catalyst) fires no `contextmenu` for a long press; Android's, deduplicated with it.
- **Parity** (the MAUI field-work pages — `FieldWorkExecution`, `PoleCensusInspection`, `FieldWorkChecklist` — host no
  map; the map a field user opens is the shared `MapWorkspace`, so nothing is blocked per page):

  | `MapLibreOptions` degrade | In MAUI |
  |---|---|
  | WMS on EPSG:3857 only, the kernel's WMS not drawn | Not applicable — MAUI composes no WMS provider (Rest + PMTiles); the kernel comes from `/tiles` |
  | Icon styles drawn as circles | Degraded, as on the Web |
  | Feature states: colour, opacity, width only | Degraded, as on the Web |
  | Reference layers without labels | Degraded, as on the Web |
  | terra-draw select-mode editing by double-click; a tile-only feature edits its overlay; no multi-geometry edit | Degraded, as on the Web; double-tap on a touch screen is on the device checklist |
  | Context menu on touch | **Fixed**: long press (`LongPressContextMenu`) |
  | Offline packs | **Fixed**: raster and vector packs drawn from their tiles; a vector pack's features are shown, not clicked, selected or snapped to (new degrade, on `MapLibreOptions`) |
  | Offline start-up | **Fixed**: libraries bundled |

- **Verified**: unit tests (composition in both modes, the CSP rewrite on the real `index.html`, the file provider, the
  readers, the renderer, the interop), `node --test` (library pins, protocol URLs, MVT layer names, pack layers), and
  headless Chrome (SwiftShader) on a page with MAUI's CSP as rewritten by the C# code, the bundled libraries served from
  the page's origin and a fake kernel on another origin: no CSP violation; the kernel's MVT feature drawn and hit and its
  raster tier drawn, every request with the bearer; a raster pack and a vector pack (layer found in the tile) drawn
  through `geoassets-pack://`; the long press opening the menu and a tap not; with the kernel unreachable, both packs
  still drawn from the bundle; with MAUI's original CSP, the worker and `style.json` refused. **Not verified on a
  device**: XD01-460 stays In Review with a device checklist (iOS, Android, Mac Catalyst).

### As built — MAUI made installable, its database encrypted (XD01-461)

`apps/GeoAssets.MAUI` and `tests/GeoAssets.MAUI.Tests`. Preparing the device run of the sections above found the app
could never have run on one; these are fixed, and the run itself is
[`docs/runbooks/maui-device-verification.md`](../runbooks/maui-device-verification.md):

- **Installable**: the project built a library (no `OutputType=Exe`, no Android `MainApplication`/`MainActivity`, no
  iOS/Mac Catalyst `Main`), so no `.apk`/`.app` existed. It is an `Exe` for Android, iOS and Mac Catalyst (Windows, built
  only on Windows and with no `Platforms/Windows` entry point, stays a library); its types became `internal` (CA1515 in
  an `Exe`), which also gave `App` the public constructor MAUI's container needs. `ValidateXcodeVersion` defaults to
  `false`, since the installed workload (26.4) predates the dev Mac's Xcode (27.2). On Android, Magick.NET's native
  assets (from `GeoAssets.Core`, no Android runtime) are excluded from the APK.
- **UIScene life cycle**: apps built with the 27 SDKs don't launch without it (observed on Mac Catalyst), so iOS and Mac
  Catalyst declare `UIApplicationSceneManifest` with MAUI's default configuration and a `SceneDelegate`; on iOS the
  MSAL.NET callback is also taken from the scene's `SceneOpenUrl` (XD01-52's `AppDelegate.OpenUrl` isn't called under scenes).
- **SQLCipher**: sqlite-net-pcl 1.11 sets its own plain SQLite provider in `SQLiteConnection`'s static constructor,
  after `Batteries_V2.Init()` had chosen SQLCipher, so the key was an ignored `PRAGMA key` and `geoassets-offline.db3`
  was plaintext since XD01-243 (seen on .NET and on the Mac Catalyst runtime: header `SQLite format 3`).
  `SqlCipherDatabase` runs that constructor first and then selects SQLCipher (`EnsureProvider`), encrypts a plaintext
  file in place before it is opened (`EncryptIfPlaintext`: `ATTACH … KEY` + `sqlcipher_export` into
  `<file>.encrypting`, renamed over it; nothing changed on failure), and `LocalOfflineDatabase` refuses a connection
  without a `cipher_version` (`RequireEncryptionAsync`). XD01-438's additive `ContentType`/`ContentEncoding` migration
  then runs on the encrypted file. `GeoAssets.MAUI.Tests` now uses the app's SQLCipher package (`SqlCipherDatabaseTests`,
  including a pre-XD01-438 database with data).
- **Still owed**: the device run (that runbook). SecureStorage needs a keychain access group, i.e. a provisioning
  profile, on the iOS simulator, iOS devices and Mac Catalyst (ad-hoc: `MissingEntitlement`); Mac Catalyst's app data is
  `~/Library` itself because the app isn't sandboxed.

---

### As built — LOD calibration & fail-fast LOD validation (XD01-439)

`core/GeoAssets.Core/Rendering/` (the pure part and the port), `providers/GeoAssets.Provider.PostgreSQL` (the PostGIS
reads), `apps/GeoAssets.Server/Tiles/` (configuration and endpoint):

- **Fail-fast validation (D7)**: `TileServingOptions.From` — called by `AddTileServing` while the `postgres-spatial`
  module registers the kernel's services, i.e. before `WebApplicationBuilder.Build()`, so a broken section stops the host
  before it is built, let alone serves (`TileLodStartupValidationTests` boots the real `Program` and asserts its startup
  throws and no client can be created) — is strict: besides the numbers and the zoom thresholds (`InvalidLodPolicyException`
  for an out-of-range zoom or `RasterFromZoom` > `VectorFromZoom` in the default `Lod` or any `Lod:Layers:{id}`, and
  `MinZoom` > `MaxZoom`), it refuses a key `GeoAssets:Tiles`, `Lod`, `Lod:Layers:{id}`, `Calibration` or `Budget` (XD01-457) does not define
  (a typo such as `Lod:VectorFromZom`, naming the key and the valid ones), a value given children or a section given a
  value, and a layer id that is not an asset type id (a GUID — read in the lowercase `D` form the tile sources compare, so an
  upper-case key still applies). Before, a typo was silently ignored (the default applied).
- **The calibration (pure, Core)**: `ITileDensitySampler` (port: `SampleSeedsAsync`, `MeasureAsync`, in the caller's
  tenant scope, every read bounded by its arguments), `LodCalibrator` and `LodCalibration` (`SampleTiles`, `FitsVector`,
  `FitsRaster`, `Recommend`), `LodCalibrationSettings` (`GeoAssets:Tiles:Calibration:*`), `TileDensitySeed`,
  `TileDensitySample`, `TileDensityAtZoom`, `DensityPercentiles` (nearest rank), `AssetTypeLodCalibration`. Per asset type:
  sample `SeedFeatures` (512) features' centroids once; from the highest zoom it is drawn at (within `MinZoom`…`MaxZoom`,
  0–18, and the type's own range) down, measure up to `SampleTiles` (32) of the tiles those seeds fall in — features and
  `ST_NPoints` per tile, at most `MaxFeaturesPerTile` (20,000) read per tile (a tile reaching it is *saturated*) — and stop
  at the first zoom whose p95 fits no tier (a lower zoom is denser still). `VectorFromZoom` = the lowest zoom of the unbroken
  run from the top whose p95 features ≤ `VectorMaxFeaturesPerTile` (2,000) and vertices ≤ `VectorMaxVerticesPerTile`
  (15,000); `RasterFromZoom` = the lowest of the run below it within `RasterMaxFeaturesPerTile` (2,500 — the raster source's
  10,000 features per 2 × 2 metatile) and `RasterMaxVerticesPerTile` (15,000); aggregates below; raster from 0 (or vector
  everywhere) when every measured zoom fits down to the lowest the type is drawn at. Tiles are picked by a fixed hash, so a
  rerun on unchanged data measures the same tiles; seeding by features leans the percentiles toward the denser tiles (the
  conservative side). The budgets are per layer: a tile carrying several dense layers costs their sum.
- **PostGIS reads**: `PostgresTileDensitySampler` (`AddPostgresTileDensitySampler`, scoped, registered by
  `PostgresSpatialModule`): seeds from a `TABLESAMPLE SYSTEM … REPEATABLE (439)` block sample sized from `pg_class.reltuples`
  (≈ 16 rows per seed wanted), topped up for a rare type by an index scan, never more than the cap and each feature once;
  one statement per zoom measuring all its tiles (`ST_TileEnvelope` with the vector source's margin over `geom_3857`, a
  `LIMIT` per tile); the vector source's tenant scope (transaction stamped by `TenantTransactionInterceptor`, the caller's
  organization's rows and the shared ones); `statement_timeout` 30 s per statement (`SET LOCAL` via `set_config`) plus a
  client-side timeout, surfaced as `TimeoutException`; a cancelled token throws before a read.
- **Surface**: `GET /tiles/lod-calibration[?assetTypes={id},…]` (`TileLodCalibrationEndpoint`, mapped by `MapTileApi`,
  `features:read` **and** `organizations:edit` — an organization's Administrator; no catalog warm-up): calibrates the caller's
  organization's visible asset types in tile layer order, at most 32 per request (the rest listed in `omittedAssetTypeIds`),
  and answers, per type, the measured densities, the current and the recommended thresholds (current visibility bounds kept),
  whether the recommendation changes a drawn zoom's tier, and the `GeoAssets:Tiles:Lod:Layers:{id}:*` settings that apply
  the changed ones. 400 for an asset type the caller does not see, 504 past a statement timeout. **Nothing is applied** —
  served tiles change only when an operator changes the configuration (and the startup validation checks it); since the
  policy is the host's, an operator calibrating several organizations takes, per type, the most conservative recommendation.
  Chosen over a periodic `BackgroundService` because the output is a decision for an operator, not a state to keep; the
  same calibrator runs offline in `GeoAssets.Bench.Render calibrate`. Logged per type (recommended and current thresholds,
  the lowest measured zoom's p95 vertices) and counted on `geoassets.tiles.lod_calibration.runs` / `.duration`
  (`outcome=completed|cancelled|timed_out|failed`) and `.recommendations` (`recommendation=changed|unchanged|none`).
- **Bench** (`tools/GeoAssets.Bench.Render`): `calibrate [--out]` (the kernel's `LodCalibrator` over `BenchTileDensitySampler`,
  a copy of the provider's statements whose answers `PostgresRenderBenchTests` asserts equal) and `tiles --lod
  <calibration.json>` (the endpoint's layer set and aggregates under that policy, its bytes asserted equal to the source's);
  the raster tier is timed by the opt-in `RasterTierBenchmarkTests` (`GEOASSETS_RENDER_BENCH_RASTER_LOD`), which references
  GeoAssets.Server — the tool cannot. On the benchmark dataset the defaults recommend Rede MT `14/14` and Setor `13/13`
  (aggregates below, no raster tier; the four other types vector everywhere); measured against the gate (amd64-emulated
  PostGIS): z8 11.4 kB per viewport (met) at p95 80.6 ms per cold tile (not met — the Setor aggregates' `ST_Centroid` over
  full-resolution polygons; was 1,002.5 ms), z12 21.7 kB / 11.6 ms (met; was 126.0 ms), z16 76.6 kB / 8.0 ms (met); z13
  75.3 ms (not met), z14 21.6 ms (met). Raster probes under looser budgets cost as much as vector or more (93–134 ms p95 at
  z12–13) and 1.1–2.8 MB of PNG per viewport, hence the raster vertex budget equal to the vector one — `docs/perf/render-baseline.md`
  ("After XD01-439").
- **Deferred**: a stored centroid column for the aggregate tier (z8's remaining 80 ms) and per-layer budgets inside a
  tile — both done by XD01-457 (below); calibrating across organizations in one request.

### As built — shared, per-organization tile versions (XD01-458)

`apps/GeoAssets.Server/Tiles/` (`TileVersions`, `TileInvalidation`, `TileVersionSync`, `TileVersionListener`),
`core/GeoAssets.Core/Rendering/` (the port `ITileVersionStore`, `TileVersionSnapshot`, `TileVersionChange`; an
`ITileInvalidation.InvalidateAsync(regions, organizationId, ct)` overload whose default is the organization-less one),
`providers/GeoAssets.Provider.PostgreSQL` (`PostgresTileVersionStore`, migration `AddTileVersions`):

- **Per-scope generation**: `{v}` is still `{style}-{epoch}-{flush}.{generation}`, but `{generation}` is the caller's
  organization's — the shared (organization-less) features' generation plus the organization's own
  (`TileVersions.GenerationOf`); an organization-less caller gets the shared one alone. The writers now name whose features
  they wrote (`PostgresAssetProvider` its organization, or `Guid.Empty` when built without one; the batch applier its
  batch's; the bulk importer the import's), and `TileInvalidation` advances that organization and every organization
  holding an active, unexpired grant on it (`TileScopeResolver.GranteesAsync` → `GetActiveGrantsIssuedByAsync`) — the
  tile sources read only own + shared rows today, so the grantees are conservative. A shared-feature write, a writer that
  names no organization, or grantees that can't be read advance the shared generation, which every scope includes. The key
  is the organization, not the full `TileCacheScope` (organization + grant hash): a grant hash is not enumerable from a
  write, and over-advancing is always safe. Eviction is unchanged (every scope's tiles in the dirty ranges); the endpoint's
  "drawn while a write was invalidated" check uses `TileVersions.Generation`, now a count of every invalidation applied.
- **Sharing (PostgreSQL `LISTEN/NOTIFY` + a durable table)**, chosen over a distributed cache because the kernel already
  owns the database — no new infrastructure — and over bumping a counter inside every writer's transaction because the
  invalidation stays after-commit (XD01-432) and per-organization row locks stay out of the write path. `tile_generations`
  (`Scope uuid` PK, `Generation bigint`; one row per scope ever advanced) and the one-row `tile_version_state` (`Epoch`,
  `Flushes`) are counters only — no tenant data, so no RLS; `geoassets_app` is granted `SELECT, INSERT, UPDATE`.
  `PostgresTileVersionStore.AdvanceAsync` bumps the scopes (sorted, so two writers never lock them in opposite orders) and,
  for a flush, the flush count with `INSERT … ON CONFLICT DO UPDATE … RETURNING`, then `pg_notify('geoassets_tile_versions',
  payload)` in the **same short transaction** (its own, never the writer's): a listener only hears committed values. The
  payload (`TileVersionNotification`, < 7,900 bytes) carries the origin, the new generations, the new flush count and the
  dirty regions; too large, the regions are merged into their union (min/max zoom); still too large, it is sent incomplete.
- **Only stored values are published**: in shared mode `TileInvalidation` moves `Generation` and evicts its own cache
  first, then publishes what the store answers; a peer's change (`TileVersionSync.ApplyAsync`) is applied in the same order —
  evict the dirty tiles (or empty the cache when they are too many), then adopt — so a new `{v}` never serves a stale cached
  tile, and every adoption keeps the larger of the held and the received value: no scope's `{v}` goes backwards. The
  replica's own notifications are skipped by origin.
- **Startup, restart, reconnect**: before the first `{v}` is published (`EnsureReadyAsync`, awaited by `style.json` and the
  tile routes) a replica reads the shared epoch (chosen at random by the first reader, `INSERT … ON CONFLICT DO NOTHING` —
  a re-created database starts a new one), flush count and shared generation, then **flushes once** (every replica's cache
  versions change, as a restart's random epoch did before): a crash between a write's commit and its announcement can't
  leave a stale tile cached anywhere. An organization's generation is read on its first request and kept up to date by the
  notifications. `TileVersionListener` (hosted, `TimeProvider` delays) holds one unpooled `LISTEN` connection with a 10 s
  keepalive; when it is lost it logs, counts `geoassets.tiles.versions.reconnects`, retries after 1 s doubling to 30 s
  (`TileVersionSyncOptions`), and on every (re)subscription treats the gap as unknown — empties the cache and re-reads every
  known scope — as it does for an incomplete notification. A change the store refuses (database down after the write's
  commit) has already been evicted locally; the listener retries flushing every replica every 5 s until it succeeds.
  Stopping the host cancels both loops and closes the connection. Peer changes are counted on
  `geoassets.tiles.versions.peer_changes` (`outcome=evicted|flushed|resynchronized`).
- **Bounded delay**: `TileVersionSharingTests` (two in-process kernel hosts over one Testcontainers PostGIS) asserts that a
  write through instance 1 evicts instance 2's cached tile and changes instance 2's `{v}` for the writer's organization
  within 5 s, while another organization's `{v}` stays on both; measured 42.7 ms (polling `style.json` every 5 ms; the NOTIFY itself is delivered on commit). A restarted instance keeps the epoch and
  the generation and has a higher flush. Single-process hosts (no `AddTileVersionSharing`) behave as before, except that
  the generation is per organization.
- **Known limits**: `{v}` does not include the grant hash, so a grant change alone does not change a grantee's URLs (the
  tile sources don't read granted rows yet); while a replica is unsubscribed it may serve its last-known `{v}` (bounded by
  the reconnect); a replica start busts every client's tile cache once (as a restart always did).

### As built — the GDAL plugin in the kernel & keyed tile source routes (XD01-459)

`apps/GeoAssets.Server` (`GeoAssets.Server.csproj`, `Dockerfile`, `Tiles/KeyedTileSources`, `KeyedTileSource`,
`PublishedTileSource`, `KeyedTileSourceReport`, `TileEndpointExtensions`, `TileStyleDocument`), `build/GeoAssets.ProviderPlugins.targets`,
`core/GeoAssets.Core/Rendering/` (`IDescribedTileSource`, `TileSourceDescription`), `core/GeoAssets.Core/Plugins/NativeLibraryOwnership.Claims`,
`PMTilesVectorTileSource` and `CogRasterTileSource` (both now `IDescribedTileSource`):

- **Packaging**: the kernel lists `<ProviderPlugin Include="..\..\providers\GeoAssets.Provider.Gdal\GeoAssets.Provider.Gdal.csproj" />`
  (condition `'$(IncludeGdalPlugin)' != 'false'`), so its build and publish output carry
  `plugins/providers/GeoAssets.Provider.Gdal/` (the folder is named after the entry assembly, as
  `DirectoryPluginAssemblySource` requires — not `plugins/providers/Gdal/`). The plugin is built for no runtime, so its
  `runtimes/` holds all four MaxRev RIDs (≈150 MB each); the packaging targets now copy only the RID folders that can run
  — the host's `RuntimeIdentifier` (the image's `linux-arm64`/`linux-x64` publish), a less specific one it starts with,
  `unix` (not on Windows) and `any` (`gdal-data`); in a build for no runtime, the SDK's own RID
  (`NETCoreSdkRuntimeIdentifier`, so a developer's kernel `bin/` gets `osx-arm64` + `any`, 117 MB, not 560 MB); a
  publish for no runtime is portable and keeps them all. The kernel's assets file, `deps.json` and output root have no
  MaxRev or Gdal assembly (`KernelGdalPluginPackagingTests`), so `GdalNativeBoundaryTests` stays green and now also
  requires the kernel to be a plugin shipper. A Linux publish fails the build (`VerifyGdalProviderPluginPublished`) when
  the plugin's entry assembly or `runtimes/<rid>/native/libgdal_wrap.so` is missing or another RID's natives are present.
- **Image size** (arm64, `docker image inspect`, same commit): **376.9 MB without the plugin, 550.4 MB with it (+173.6 MB,
  +46 %)**; the plugin folder is 154 MB of `linux-arm64` natives plus `gdal-data` and the managed bindings. **Decision:
  ship it by default** — Docker build arg `INCLUDE_GDAL_PLUGIN` (default `true`; `false` passes
  `-p:IncludeGdalPlugin=false` to restore and publish). Default on, because the acceptance of this ticket is the stock
  image serving PMTiles/COG, one image per release avoids a second tag to build, scan and promote, and the cost is disk
  and one pull per node, not memory or startup (registering runs no native code; GDAL loads on the first COG
  description or tile). A deployment that serves no keyed source and wants the smaller image builds with
  `INCLUDE_GDAL_PLUGIN=false`: no plugin folder, so `AddProviderPluginsFromDirectory` skips the absent default
  directory and the kernel starts exactly as before (`/tiles/sources/*` is then 404).
- **Routes**: `GET /tiles/sources/{id}/{v}/{z}/{x}/{y}.mvt` and `.png`, `RequireAuthorization("features:read")`,
  `WithoutOrganizationCatalogWarmup()`, answered by the same `TileResult` as the layer-set tiles (gzip once for MVT,
  `204` for an empty MVT, a transparent PNG for an empty raster, content `ETag`/`304`). One generic `sources` segment
  instead of `pmtiles`/`cog`: the kernel knows only the Core contracts, and the extension already says vector or raster
  (as for the layer sets); the six-segment shape never collides with `/tiles/{set}/{v}/{z}/{x}/{y}`. `{id}` is the key of
  a keyed `IVectorTileSource` (`.mvt`) or `IRasterTileSource` (`.png`) that is also an **`IDescribedTileSource`** — the
  new Core port by which a source says its version, the layers to request, its zooms and bounds
  (`TileSourceDescription`, validated). `KeyedTileSources` lists those keys from the service collection at its first
  resolution (after every module and plugin registered), and resolves them with `GetKeyedService` — the kernel never
  names the plugin. Anything else is 404 (unknown id, wrong format, an undescribed keyed source); bad segments or
  addresses 400; anonymous 401, without `features:read` 403.
- **Versioning**: `{v}` is the source's own `TileSourceDescription.Version`, not the layer sets' `{style}-{epoch}-{flush}.{generation}`:
  a deployment file changes with no write and no organization. PMTiles: a hash (16 hex) of the file's length and
  modification time when the archive is opened — the archive stays open, so the bytes always come from that file and a
  replaced file takes a restart. COG: the same hash, re-checked on every call (the raster is opened per tile, so a
  replaced file is served at once under a new `{v}`); a `/vsi…` path hashes the path (a remote raster is taken to be
  immutable under its URL). A tile is `immutable` only while `{v}` equals the current version, `private, no-cache`
  otherwise. Cached through the host `ITileCache` up to `MaxCachedZoom` under `TileCacheKey(deployment/sources scope, id,
  version, tile, format)` — a new version is a new key, so nothing stale is served; writes' range evictions and resyncs
  also evict these entries (harmless misses).
- **Scoping decision**: a keyed source is a file of the deployment, not an organization's data. Any caller with
  `features:read`, of any organization or none, reads all of it, and its tiles are cached **once for every caller**
  (`TileEndpointExtensions.DeploymentScope`, `deployment/sources` — an organization scope is 32 hex digits, so it can't
  collide). An operator who configures `GeoAssets:Gdal:PMTiles|Cog` on the kernel publishes those files to every
  organization; one organization's data belongs in its catalog, never in a keyed source.
- **`style.json`** (additive — with no keyed source the body, and so the `ETag`, is byte-for-byte the previous one):
  each source the kernel serves becomes a source `geoassets-source-{mvt|png}-{id}` (`tiles` under its `{v}`, its own
  `minzoom`/`maxzoom`, `bounds` when known, `tileSize` 256 for rasters), drawn below every kernel layer: a raster's one
  raster layer, then per MVT layer of a vector source a fill, a line (lines and polygon outlines) and a circle layer in
  `RenderStyle.DefaultColor`; rasters first. PMTiles describes its metadata's `vector_layers` that are tile key segments
  (none → it fails to describe), the header's zooms (clamped to the pyramid) and bounds; COG its one layer, zooms 0 to the
  first zoom whose 256 px tiles are at least as fine as its pixels once warped to EPSG:3857 (`gdalwarp -of VRT`), and
  that warped extent. A source that fails to describe itself is logged and left out, never failing the style. The
  MapLibre client (`geoassets.maplibre.js` `isTileSource`) now adds the layers of `geoassets-source-*` sources with the
  kernel's own (they follow `hideTileLayers`, `{v}` swaps and the 401 re-point like them); the token scope (`/tiles/`)
  already covers their URLs.
- **Startup report**: `KeyedTileSourceReport` (hosted, in the background) describes every keyed source once and logs it
  (a broken file is a warning at startup, the host keeps running), then each plugin loaded from the plugin directory with
  its load context and the native libraries `LoadUnmanagedDll` resolved from its folder, then every
  `NativeLibraryOwnership.Claims` entry with its owner and load context.
- **Gateway**: unchanged. `/tiles/sources/**` is under the kernel catch-all `/tiles/{**catch-all}` and classified
  `RateLimiting:Tiles` (`GatewayProxyBehaviourTests`, `GatewayRateLimitPoliciesTests` extended).
- **Container proof** (arm64 image of this branch, throwaway PostGIS, `basemap.pmtiles` from `ogr2ogr -f PMTiles` and a
  COG from `gdal_translate -of COG` mounted read-only): the startup report logged `ortho` (png, layers `ortho`, zooms 0–9) and `basemap`
  (mvt, layers `roads`, zooms 0–10) under their file versions, the plugin `GeoAssets.Provider.Gdal` loaded from
  `/app/plugins/providers/GeoAssets.Provider.Gdal` in load context `GeoAssets.ProviderPlugin:GeoAssets.Provider.Gdal`
  with `libgdal_wrap.so`, `libogr_wrap.so` and `libosr_wrap.so` resolved by its `LoadUnmanagedDll` from
  `runtimes/linux-arm64/native/`, and one claim: native library `gdal` owned by `GeoAssets.Provider.Gdal` in that load
  context. `/app` has no MaxRev assembly. Anonymous `style.json`, `/tiles/sources/basemap/{v}/8/97/135.mvt`,
  `/tiles/sources/ortho/{v}/9/201/270.png` and an unknown id are all `401` (an invalid bearer too, `invalid_token`),
  `/healthz` `200`. No CIAM token for a throwaway host could be minted, so the `200`/`404`/cache-header answers are
  proven on the TestServer (`KeyedTileSourceEndpointTests`, with keyed test sources registered as the plugin registers
  its own). The `INCLUDE_GDAL_PLUGIN=false` image started on the same database with no `/app/plugins`, `/healthz` `200`.

### As built — distributor silo entries from their own tiles (XD01-484)

Child 2 of epic XD01-482 (after XD01-483's `/silos/{tenantDomain}/tiles/**` gateway routes and prefixed `style.json`
tile URLs). `ProviderPoolPanel.razor` and `MapContainer.razor.cs` are unchanged.

- **Contract (Core, additive)**: `IRemoteAssetProvider.TenantDomain` (a default interface member, `null` = the kernel)
  names the silo a remote provider reads; `Core.Providers.TenantDomain` holds the header name (`X-Tenant-Domain`) and the
  host-name check (`IsValid`) the `rest`, `wms` and `wfs` plugins now share.
- **REST entry**: the `rest` plugin's optional `tenantDomain` (refused at create unless a host name) makes
  `RestProviderFactory.CreateAsync(url, tenantDomain)` add the header to that entry's own `"GeoAssetsServer"` client (the
  gateway's header-routed silo routes take `/api/**`; the MSAL bearer is the kernel scope's, as for any URL under the
  gateway). Such an entry is a read-only view: `RestAssetProvider.SiloCapabilities` (no `InteractiveEditing`/
  `VectorImport`), no `GET features` at creation (a silo answers it `422 catalog.enumeration-limit` for a large
  organization) — only asset types, layers and layer rules — and every write is dropped, nothing sent.
- **Which style**: `HybridLodMapLayerRenderer.CanRender` takes a `HybridLod` remote entry naming a silo when its address
  is on the origin of `SiloStyleUrl(domain)` = `MapLibreOptions.ResolveSiloStyleUrl`: `{gateway}/silos/{domain}/` +
  `MapInterop:MapLibre:StyleUrl`'s path under the gateway (its `?layers=` kept; an absolute style elsewhere falls back to
  `tiles/style.json`); `null` without a gateway or for an invalid domain, so a silo's tiles are only ever addressed on
  the gateway. A Rest entry without a domain is the kernel's, exactly as before.
- **One state per style**: the renderer keys its per-map state by (map, style) — the kernel's key is the div id, as
  before; a silo's adds its upper-cased domain — so each style has its own entries, shown tile info, `{v}`, pending
  writes, overlay and hidden tile copies. `IMapTileLayerInterop` gained overloads taking a `tenantDomain` (`null` = the
  kernel's methods, called unchanged; default implementations draw no silo) and `MapTileStyleRefreshedEventArgs.TenantDomain`;
  a refresh releases only its own style's writes; removing a style's last entry hides only that style (two entries of
  one silo share its tiles).
- **MapLibre (`geoassets.maplibre.js`)**: `state.tileSets` maps `''` to the kernel's tile set and a lower-cased domain
  to a silo's. A silo's style is scoped on read (`scopeTileStyle`): every source id, layer id and layer source becomes
  `geoassets-silo:{domain}/{id}` (`scopedTileId`/`unscopeTileId`; the MVT `source-layer`s stay the asset type ids), so
  the kernel and any number of silos coexist. Each set has its own token (`GetTileAccessFromJs` asked for its style URL),
  `{v}` swap (`planStyleUpdate` over the scoped style), hidden ids, 401 retry and settle wait. `transformRequest` sends a
  bearer only for a URL under a set's token scope, the most specific winning (`tokenSetFor`) — a silo's is
  `siloTilesScope` = `{gateway}/silos/{domain}/tiles/`, and `showTileLayers` refuses a silo style outside it. Hit tests,
  states, visibility and snapping span every set; a double-click on a silo's tile selects and never starts an edit.
  `hideTileLayers(divId, domain)` removes that silo's sources and layers and forgets the set; the kernel's only hides.
- **Leaflet modes: no silo tiles (XD01-485 decision, enforced by XD01-489)**: `HybridLodMapLayerRenderer.CanRender`
  declines a silo entry unless the map is in MapLibre mode, whatever `LeafletTileSplit` says, so its style is never
  read and `VectorFeatureMapLayerRenderer` draws its bounded `features/bounds` page (`X-Tenant-Domain` on). The silo
  overloads of `MapInteropService` call no JS outside MapLibre, and the Leaflet split in `geoassets.js` is the kernel's
  only (`state.kernelTiles`; a call with a `tenantDomain` does nothing). XD01-484 had first drawn a silo's raster tier
  in the split (`state.siloTiles`); that path was removed.
- **Refresh**: `MapInteropService` keeps one `MapTileStyleRefresher` per silo, attached to a map on its first show and
  detached on hide/destroy, re-reading every `StyleRefreshInterval` only (`refreshTileStyle(divId, domain)`) — this
  client's writes go to the kernel's refresher alone, since a silo entry writes nothing.
- **Verified headless** (Chrome `--headless=new` + SwiftShader, MAUI's bundled MapLibre 5.24.0, a node fake gateway with
  hand-encoded MVT and PNG, bearer required): the kernel, `coelba.local` and `cemar.local` drawn together (red, green,
  blue pixels; hits from `geoassets`, `geoassets-silo:coelba.local/geoassets`, `geoassets-silo:cemar.local/geoassets`);
  clicks reach .NET with each tile feature's id; hiding `c-pole` in COELBA filtered only COELBA's layer; COELBA's
  refresh moved only its source to `c-e1-0.2`, the kernel's then only its own to `k-e1-0.2`, CEMAR's stayed `m-e1-0.1`;
  removing COELBA removed its sources and layers and left the other two drawn; every gateway `GET` (styles and tiles)
  carried the bearer, a keyed raster source on another origin was fetched with none (and no preflight asking for one),
  no token was in any URL, and a silo style on another origin or another silo's path was refused. (The Leaflet split
  of silos verified then was removed by XD01-489.)
- **Not done**: a tile-only silo feature can be clicked and hovered but not selected as an overlay — the entry holds no
  features to read by id, and `IAssetProvider.GetById` is synchronous.
- **Measured on the real COELBA silo (XD01-485, `docs/perf/XD01-485-silo-hybrid-tiles.md`)**: 4,169,154 features, a
  signed-in Chrome, through the gateway.
  - **What works:** MapLibre draws COELBA from `/silos/coelba.local/tiles/…` next to the kernel's `/tiles/…`, with
    distinct URLs and no cache mix-up. Unknown silos get a gateway 404. Silo memory peaked at 343 MiB, with no query
    left running.
  - **Bytes:** all of Bahia (z5.3) is 2.0 MB decoded or about 477 KB gzip, against a 9.4 MB WFS page that holds only
    10,000 features (about 4.7× decoded). z8 is 14.4 MB decoded with a 12 s cold first draw.
  - **Before calibration:** the ≥ 10× state-wide target was not met with the default LOD policy (dense types discrete
    from low zooms).
  - **After applying the XD01-439 calibration** (9 types switched to vector at z10–15, aggregates below, no raster tier;
    `${COMPANY}.tiles.env`, PR #213): all of Bahia is 422 KB decoded, about **22×** smaller than a WFS page, so the
    target is met; z8 is 1.37 MB with a 3.3 s cold first draw.
  - **Still open:** the Leaflet split keeps the bounded GeoJSON fallback, because the calibration recommends no raster
    tier. A silo is viewed from tiles in MapLibre mode.

### As built — summary

Each ticket was merged into `develop` as one squash commit, after the oracle passed (`verify-agent-worktree.sh`,
`verify-solid-contracts.py`) and the full `dotnet test` run had no failures. Each wave also passed a gate on the
combined `develop` before the next wave started: the oracle, the full suite, a Docker redeploy of `deploy/server` +
`deploy/web`, `/healthz` and `run-agentic-qa.py --scope all`.

| Track | Ticket | PR | Commit |
|---|---|---|---|
| 0 | XD01-420 render benchmark & baseline | #156 | `ebf17f92` |
| 1 | XD01-421 `IProviderPluginModule`, `ProviderHostTargets` | #155 | `3700d886` |
| 1 | XD01-422 `IProviderCapabilities` + renderer chain | #157 | `29b5985a` |
| 1 | XD01-423 `IWorkbookReader` to Core, binary-file picker | #158 | `b23a3b56` |
| 1 | XD01-424 Shapefile split + IpBilling guard | #159 | `b4646a9f` |
| 2 | XD01-425 provider plugin modules | #160 | `abcf8b07` |
| 2 | XD01-426 `StaticAssemblyPluginSource` | #161 | `86ed088b` |
| 2 | XD01-427 `PluginLoadContext` + directory source | #164 | `c5a10363` |
| 2 | XD01-428 host composition through discovery | #167 | `1683d8c2` |
| 3 | XD01-429 client viewport quick wins | #163 | `fdbc8df8` |
| 3 | XD01-430 server render query quick wins | #168 | `34eb90cf` |
| 4 | XD01-431 tile/LOD/cache contracts | #170 | `ca265ae2` |
| 4 | XD01-432 `geom_3857` + `PostgresVectorTileSource` | #171 | `ef4c31cc` |
| 4 | XD01-433 `SkiaRasterTileSource` | #173 | `a5e3e04c` |
| 4 | XD01-434 `/tiles` endpoints + caching | #175 | `823fd854` |
| 5 | XD01-435 `MapRenderMode.MapLibre` | #176 | `b708809d` |
| 5 | XD01-436 `HybridLodMapLayerRenderer` | #177 | `454e1a7a` |
| 6 | XD01-437 `GeoAssets.Provider.Gdal` | #181 | `3cd49de3` |
| 6 | XD01-438 MAUI offline PMTiles | #182 | `f46c6568` |
| 6 | XD01-439 LOD calibration + fail-fast validation | #183 | `bd792175` |

**Performance gate** (bench, 200k features, Apple M5; `docs/perf/render-baseline.md`). Through XD01-439 PostGIS ran
amd64 under emulation on the arm64 host, which inflates database times; XD01-457 measured that image and a native arm64
build of the same PostgreSQL 16.4 / PostGIS 3.4.3 (`imresamu/postgis:16-3.4`), in paired runs:

| Zoom | Viewport bytes: baseline → XD01-434 → XD01-439 (= XD01-457) | Cold p95 per tile, emulated: XD01-434 → XD01-439 → XD01-457 | Native: before → XD01-457 | Gate |
|---|---|---|---|---|
| z8 | 18.15 MB → 890.6 kB → 11.4 kB | 1,002.5 → 80.6 → **10.1 ms** | 33.8 → **7.0 ms** | **met** (bytes ≥ 10×, time) |
| z12 | → 653.1 kB → 21.7 kB | 126.0 → 11.6 → **4.9 ms** | 7.0 → **3.8 ms** | met |
| z13 (switch zoom) | → — → 478 kB | — → 75.3 → **16.8 ms** | 46.1 → **10.5 ms** | **met** |
| z14 (switch zoom) | → — → 189.8 kB | — → 21.6 → **3.7 ms** | 13.2 → **3.4 ms** | met |
| z16 | → 76.6 kB → 76.6 kB | 8.2 → 8.0 → **2.5 ms** | 4.8 → **1.7 ms** | met |

XD01-457: the aggregate tier reads the stored, GiST-indexed `geom_3857_centroid` (migration `AddGeoEntityGeom3857Centroid`,
a table rewrite) instead of an `ST_Centroid` per row; each discrete feature's `ST_AsMVTGeom` is computed once (it was
computed twice) after a Douglas–Peucker `ST_Simplify` instead of `ST_SimplifyPreserveTopology`; the asset types' zoom
ranges are resolved per layer, not per row; and `GeoAssets:Tiles:Budget` (`MaxFeaturesPerTile` 10,000,
`MaxFeaturesPerLayer` unset = the tile's, `Layers:{assetTypeId}`, strictly validated) caps a dense layer inside a tile.
Native hardware alone already met the gate at `develop`, z13 with little margin. Cached tiles answer in under 1 ms at
every zoom. Zero full-map clears on pan was checked in headless Chrome against a fake kernel for MapLibre mode
(XD01-435/436), then in a real signed-in Chrome against the local `deploy/server` + `deploy/web` stack (XD01-462,
2026-11-27, 44 features):
- **Leaflet** (Canvas, `LeafletTileSplit` on): `L.Map`/`L.LayerGroup` were instrumented. A zoom and two pans, each
  reloading the viewport, added and removed nothing. A pan that moved every feature out of view removed them one by
  one (44 removes), with `clearLayers` never called.
- **MapLibre**:
  - `style.json` was read through the gateway, and the kernel's `.mvt` tiles were drawn with the bearer.
  - A jump and several zooms made no `addSource`/`removeSource`/`removeLayer`/`setStyle` call. All rendered features
    came from the `geoassets` tile source and none from the GeoJSON overlay.
  - Selecting a feature hid its tile copy by id and drew it from the overlay, so it was not drawn twice.
- **Not exercised in the browser:** a write refreshing `{v}` (no data was written), the 401 → new token → retry path,
  and snapping.

**Open follow-ups** (outside ADR-002's tickets):
- The tile cache is per replica (each evicts on every replica's writes since XD01-458, which also made `{v}` per
  organization and shared through PostgreSQL); a shared cache (e.g. HybridCache over Redis) would also share the drawings.
- The kernel's keyed PMTiles/COG sources (XD01-459) are deployment-wide only: no per-organization keyed source, no
  `{v}` change for a remote COG replaced under the same URL, and the generic `style.json` layers of a keyed vector
  source paint every MVT layer in one default color.
- COG *export* is not built (no raster catalog to export from); FlatGeobuf/GeoParquet (XD01-466) and PMTiles (XD01-472)
  export are, wired only into the network import CLI's `plan --export`. The PMTiles writer doesn't expose GDAL's per-tile
  size/feature limits.
- MAUI's MapLibre mode (XD01-460) and its offline packs, the MAUI pickers and the SQLCipher migration are unverified on a
  device: XD01-461's runbook (`docs/runbooks/maui-device-verification.md`) and XD01-460's checklist A–G.
- XD01-467 measured the `geom_3857` and `geom_3857_centroid` table rewrites on 1 M bench rows (native arm64:
  `ACCESS EXCLUSIVE` 55.5 s and 28.5 s, peak extra disk 2.2× and 1.05× the table; at the kernel's startup with the
  default 30 s command timeout the migration is retried seven times and fails after 4 min 29 s, applying nothing).
  Decision: the migrations stay as shipped, and a populated database gets them by hand in a write-frozen window before
  the new image rolls — [`docs/runbooks/geo-entity-table-rewrites.md`](../runbooks/geo-entity-table-rewrites.md). The
  lower-lock alternative (trigger-kept column, batched backfill, `CREATE INDEX CONCURRENTLY`) was rejected: it changes
  the applied schema and cost 4.2× the time, 5.6× the WAL and a 1.8× table. Still owed: one run against a non-local,
  silo-sized database.

## Part 4 — Verification Gates

- **Performance**: `z8` viewport bytes down by $\ge 10\times$, server p95 per tile $< 50\text{ ms}$, zero full-map clears on pan (recorded in `docs/perf/render-baseline.md`).
- **Build & Tests**: `dotnet build GeoAssets.sln` (`TreatWarningsAsErrors=true`), full xUnit suites including `PostgresFact` integration tests and `Category=Architecture` guardrails (`ProviderPostgreSqlReferenceTests`, `ServerProviderReferenceTests`, zero `using GeoAssets.Provider.*` in `IpBilling.Server`, zero `is IWmsProvider` in `GeoAssets.Shared/Components`).
- **SOLID & Worktree Gate**: `python3 scripts/verify-solid-contracts.py --target .` and `./scripts/verify-agent-worktree.sh .` exit `0`.
