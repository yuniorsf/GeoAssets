using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// One <see cref="LayerRule"/> of an asset type that has a <see cref="ProjectRuleOverride"/> (XD01-503), as
/// <c>geoassets.maplibre.js</c> needs it to compile the overrides into the tile layers' filters and paint: every rule of
/// that type is sent, in evaluation order (<see cref="Priority"/>, its override's when it has one), since a feature belongs
/// to the first rule whose <see cref="Conditions"/> all hold. A rule without an override is <see cref="Visible"/>,
/// <see cref="Selectable"/> and has no <see cref="Style"/>. <see cref="LayerColor"/> is its layer's color (null when its
/// layer is gone), drawn instead of the style's own when <see cref="PriorityChanged"/> reorders the type's rules.
/// </summary>
public sealed record MapLibreRuleScope(
    string AssetTypeId,
    string RuleId,
    int Priority,
    bool PriorityChanged,
    bool Visible,
    bool Selectable,
    ProjectStyleOverride? Style,
    IReadOnlyList<MapLibreRuleCondition> Conditions,
    string? LayerColor);
