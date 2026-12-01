namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>What kind of source a <see cref="LayerLegendSourceNode"/> groups (XD01-504).</summary>
public enum LayerLegendSourceKind
{
    /// <summary>A REST entry of the shared kernel (no tenant domain).</summary>
    Kernel,

    /// <summary>A REST entry of a distributor silo (<see cref="Core.Interfaces.IRemoteAssetProvider.TenantDomain"/>).</summary>
    Silo,

    /// <summary>A WMS entry (raster tiles).</summary>
    Wms,

    /// <summary>A WFS entry.</summary>
    Wfs,

    /// <summary>Any other entry (local storage, Shapefile, PostgreSQL, an offline pack…).</summary>
    Other,
}
