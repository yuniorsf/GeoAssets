namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// What the catalog says about one asset type's point markers (XD01-509), for <c>geoassets.maplibre.js</c> to draw its
/// tile points as the tile style draws their color: a feature's own <c>layerId</c> layer (<see cref="Layers"/> — every
/// catalog layer, its marker laid over the type's), else the first of <see cref="Rules"/> (in evaluation order) whose
/// conditions all hold, else <see cref="Type"/> (its default layer's marker, else its own). Sent only for a type some
/// marker of which isn't a circle.
/// </summary>
public sealed record MapLibreTypeMarkers(
    string AssetTypeId,
    MapLibreMarker Type,
    IReadOnlyList<MapLibreLayerMarker> Layers,
    IReadOnlyList<MapLibreRuleMarker> Rules);
