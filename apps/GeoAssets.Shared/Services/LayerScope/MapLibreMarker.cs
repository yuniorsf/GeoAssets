namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// A catalog style's point marker as <c>geoassets.maplibre.js</c> takes it (XD01-509): <see cref="Shape"/> a
/// <see cref="Core.Models.MarkerShape"/>'s name (<see cref="Core.Models.MarkerShapes.Name"/>) or <c>null</c> (none set),
/// <see cref="IconUrl"/> the icon URL or <c>null</c> — a layer's already laid over its asset type's
/// (<see cref="Core.Models.MarkerShapes.Of"/>, <see cref="Core.Models.MarkerShapes.IconOf"/>). The map lays a Project's
/// overrides over it and draws <see cref="Core.Models.MarkerShapes.Effective"/>. <see cref="Tint"/> (XD01-510) is whether
/// the icon is drawn tinted (<see cref="Core.Models.MarkerShapes.TintOf"/>), <c>null</c> = not set (untinted).
/// </summary>
public sealed record MapLibreMarker(string? Shape, string? IconUrl, bool? Tint = null);
