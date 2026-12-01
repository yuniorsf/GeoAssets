using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// The layer scope of one tile set on a MapLibre map (XD01-503): <see cref="TenantDomain"/> is the set's key —
/// <c>""</c> for the kernel's, else the silo's host name (matched ignoring case: the map keys it in lower case,
/// <c>tileSetKeyOf</c>).
/// </summary>
public sealed record MapLibreTileSetScope(
    string TenantDomain,
    IReadOnlyList<ProjectLayerOverride> Layers,
    IReadOnlyList<MapLibreRuleScope> Rules,
    IReadOnlyList<ProjectClassificationScheme> Classifications);
