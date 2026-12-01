namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// One <see cref="Core.Models.LayerRule"/> of an asset type with its layer's marker (XD01-509): <see cref="Marker"/> is
/// <c>null</c> when its layer is gone (the type's default then applies, as the tile style's color does).
/// </summary>
public sealed record MapLibreRuleMarker(string RuleId, IReadOnlyList<MapLibreRuleCondition> Conditions, MapLibreMarker? Marker);
