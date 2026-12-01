namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>The marker of the catalog layer <see cref="LayerId"/> (lower-case <c>D</c> format, as the tiles' <c>layerId</c>
/// property names it) for one asset type's points (XD01-509).</summary>
public sealed record MapLibreLayerMarker(string LayerId, MapLibreMarker Marker);
