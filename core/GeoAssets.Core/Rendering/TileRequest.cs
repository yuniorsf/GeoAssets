namespace GeoAssets.Core.Rendering;

/// <summary>What a tile source is asked for (XD01-431): the tile at <see cref="Address"/> of <see cref="LayerSet"/>.</summary>
public sealed record TileRequest
{
    /// <summary>The tile at <paramref name="address"/> of <paramref name="layerSet"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="layerSet"/> is <c>null</c>.</exception>
    public TileRequest(TileLayerSet layerSet, TileAddress address)
    {
        ArgumentNullException.ThrowIfNull(layerSet);
        LayerSet = layerSet;
        Address = address;
    }

    /// <summary>The layers the tile carries.</summary>
    public TileLayerSet LayerSet { get; }

    /// <summary>Which tile.</summary>
    public TileAddress Address { get; }

    /// <summary>
    /// The custom attributes each discrete feature also carries beyond those its layer rules read (XD01-512, the canonical
    /// <see cref="TileRequestedProperties"/>); empty = none. Aggregate and raster tiles ignore them.
    /// </summary>
    public IReadOnlyList<string> Properties { get; init => field = value ?? []; } = [];
}
