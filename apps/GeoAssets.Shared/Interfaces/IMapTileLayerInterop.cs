namespace GeoAssets.Shared.Interfaces;

/// <summary>
/// The kernel's tile layers on a map (XD01-436) — <c>/tiles/style.json</c> (XD01-434), which
/// <see cref="Services.Rendering.HybridLodMapLayerRenderer"/> draws a kernel provider entry from. Kept apart from
/// <see cref="IMapInterop"/>, as <see cref="IMapSelectionInterop"/> is, so its doubles stay untouched.
/// <list type="bullet">
///   <item><see cref="Services.MapRenderMode.MapLibre"/>: the style's vector and raster layers, which
///   <c>geoassets.maplibre.js</c> loads when the map registers its handlers but keeps off until
///   <see cref="ShowTileLayersAsync(string)"/> (XD01-486): a map without a kernel entry draws none of the kernel's tiles.</item>
///   <item>The Leaflet modes, with <see cref="Services.MapInteropOptions.LeafletTileSplit"/>: one XYZ layer of the style's
///   raster tiles over the zooms of its raster tier (the interim split), each tile fetched with the bearer token
///   <c>MapContainer.GetTileAccessFromJs</c> answers and shown as an object URL — the token is never in a URL.</item>
/// </list>
/// A map can also draw the tiles of distributor silos (XD01-484), each from its own style under the gateway
/// (<c>/silos/{tenantDomain}/tiles/style.json</c>, XD01-483): the overloads taking a <c>tenantDomain</c> act on that
/// silo's layers only — in MapLibre mode its sources and layers carry ids scoped to the silo, so the kernel and any number
/// of silos coexist — and a null domain is the kernel's, as the overloads without one. An implementation that draws no
/// silo keeps the defaults: a silo's style can't be read (<see cref="ShowTileLayersAsync(string, string?)"/> answers
/// null) and nothing else happens.
/// </summary>
public interface IMapTileLayerInterop
{
    /// <summary>
    /// Shows the tile layers (reading the style first when the map has none yet) and answers what the style publishes;
    /// <c>null</c> when it can't be read (unreachable, refused, not a style), in which case nothing is drawn from it.
    /// Idempotent. Starts following the style's <c>{v}</c> (<see cref="TileStyleRefreshed"/>).
    /// </summary>
    Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId);

    /// <summary>Takes the tile layers off the map until <see cref="ShowTileLayersAsync"/> shows them again.</summary>
    Task HideTileLayersAsync(string divId);

    /// <summary>
    /// Hides the tile copy of every feature in <paramref name="featureIds"/> (replacing the set hidden before): their
    /// GeoJSON overlay, or nothing for a deleted one, is drawn instead. MapLibre filters the vector tile layers by the
    /// tiles' promoted <c>id</c>, so a hidden copy is neither drawn nor hit by a click, hover or snap; a raster tile can't
    /// hide one feature, so the Leaflet split ignores this.
    /// </summary>
    Task SetHiddenTileFeaturesAsync(string divId, IReadOnlyCollection<string> featureIds);

    /// <summary>Raised after each re-read of a shown map's tile style (after this client's writes and periodically) — a
    /// silo's with its <see cref="MapTileStyleRefreshedEventArgs.TenantDomain"/>.</summary>
    event EventHandler<MapTileStyleRefreshedEventArgs>? TileStyleRefreshed;

    /// <summary><see cref="ShowTileLayersAsync(string)"/> for the silo <paramref name="tenantDomain"/>'s style (XD01-484);
    /// null = the kernel's. A silo's tiles are drawn in <see cref="Services.MapRenderMode.MapLibre"/> only (XD01-485, XD01-489): in
    /// the Leaflet modes the silo calls read no style and answer null / do nothing.</summary>
    Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId, string? tenantDomain) =>
        tenantDomain is null ? ShowTileLayersAsync(divId) : Task.FromResult<MapTileStyleInfo?>(null);

    /// <summary>
    /// <see cref="ShowTileLayersAsync(string, string?)"/> telling the map whether the silo's tile features may be edited
    /// (XD01-495): <paramref name="editable"/> — the silo entry's <c>InteractiveEditing</c>, from its write access — makes a
    /// double-click on its tiles start an edit, as on the kernel's; otherwise it only selects. Ignored for the kernel's.
    /// </summary>
    Task<MapTileStyleInfo?> ShowTileLayersAsync(string divId, string? tenantDomain, bool editable) =>
        ShowTileLayersAsync(divId, tenantDomain);

    /// <summary>
    /// Tells the style of the silo <paramref name="tenantDomain"/> (null = the kernel's) that this client wrote one of its
    /// features (XD01-495), so it is re-read after <c>WriteRefreshDelay</c> and the write's tiles replace its overlay — a
    /// silo's style is otherwise re-read only periodically.
    /// </summary>
    void NotifyTileWrite(string? tenantDomain)
    {
    }

    /// <summary><see cref="HideTileLayersAsync(string)"/> for the silo <paramref name="tenantDomain"/>'s layers, which
    /// are taken off the map with their sources (XD01-484); null = the kernel's.</summary>
    Task HideTileLayersAsync(string divId, string? tenantDomain) =>
        tenantDomain is null ? HideTileLayersAsync(divId) : Task.CompletedTask;

    /// <summary><see cref="SetHiddenTileFeaturesAsync(string, IReadOnlyCollection{string})"/> within the silo
    /// <paramref name="tenantDomain"/>'s layers only (XD01-484); null = the kernel's.</summary>
    Task SetHiddenTileFeaturesAsync(string divId, IReadOnlyCollection<string> featureIds, string? tenantDomain) =>
        tenantDomain is null ? SetHiddenTileFeaturesAsync(divId, featureIds) : Task.CompletedTask;
}
