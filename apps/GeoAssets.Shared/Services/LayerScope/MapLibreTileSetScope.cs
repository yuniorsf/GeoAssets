using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// The layer scope of one tile set on a MapLibre map (XD01-503): <see cref="TenantDomain"/> is the set's key —
/// <c>""</c> for the kernel's, else the silo's host name (matched ignoring case: the map keys it in lower case,
/// <c>tileSetKeyOf</c>). Its <see cref="Labels"/> (XD01-505) become symbol layers over the set's asset type layers.
/// </summary>
public sealed record MapLibreTileSetScope(
    string TenantDomain,
    IReadOnlyList<ProjectLayerOverride> Layers,
    IReadOnlyList<MapLibreRuleScope> Rules,
    IReadOnlyList<ProjectClassificationScheme> Classifications)
{
    /// <summary>The set's drawn labels (XD01-505, <see cref="MapLibreLayerScope.LabelsOf"/>): enabled, with a text field,
    /// one per asset type.</summary>
    public IReadOnlyList<ProjectLabelConfig> Labels { get; init; } = [];

    /// <summary>The catalog's point markers of the set's asset types whose markers aren't all circles (XD01-509,
    /// <see cref="MapLibreTypeMarkers"/>); the map lays the set's overrides over them.</summary>
    public IReadOnlyList<MapLibreTypeMarkers> Markers { get; init; } = [];

    /// <summary>The custom attributes the set's vector tiles are asked for (XD01-512, <see cref="MapLibreTileProperties.Plan"/>'s
    /// <see cref="MapLibreTilePropertyPlan.Requested"/>): canonical, at most the cap; empty = none, the tiles' URLs as the style has them.</summary>
    public IReadOnlyList<string> Properties { get; init; } = [];
}
