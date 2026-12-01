namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// A Project marker shape as <c>geoassets.maplibre.js</c> takes it (XD01-511, <see cref="MapLibreLayerScope.MarkerSymbols"/>):
/// <see cref="Id"/> (lower-case <c>D</c> format — what a style override's <c>markerSymbolId</c> names), <see cref="Version"/>
/// (its image is <c>geoassets-marker-custom-{Version}</c>), <see cref="Outline"/> (the normalized rings,
/// <see cref="Core.Models.ProjectMarkerSymbol.Outline"/>) and <see cref="Anchor"/> (<c>bottom</c>, else <c>null</c> = centre).
/// </summary>
public sealed record MapLibreMarkerSymbol(string Id, string Version, string Outline, string? Anchor);
