namespace GeoAssets.Core.Models;

/// <summary>
/// Layer visibility/order overrides for a <see cref="Project"/>. Since Project schema v2 (XD01-501) also rule
/// overrides, persisted classifications and labels — every entry scoped by its <c>TenantDomain</c>
/// (<c>null</c> = the shared kernel's, else a distributor silo's host name). Since schema v3 (XD01-511) also the Project's
/// marker shape library (<see cref="MarkerSymbols"/>), usable on every tenant's tile sets.
/// </summary>
public sealed class ProjectLayerScope
{
    /// <summary>Empty means defer entirely to normal <see cref="Layer"/>/<see cref="LayerRule"/> resolution.</summary>
    public List<ProjectLayerOverride> Overrides { get; init => field = value ?? []; } = [];

    /// <summary>Per-<see cref="LayerRule"/> overrides (XD01-501). Empty = every rule as resolved; a JSON <c>null</c> reads as empty.</summary>
    public List<ProjectRuleOverride> RuleOverrides { get; init => field = value ?? []; } = [];

    /// <summary>Persisted thematic classifications (XD01-501). A JSON <c>null</c> reads as empty.</summary>
    public List<ProjectClassificationScheme> Classifications { get; init => field = value ?? []; } = [];

    /// <summary>Label settings (XD01-501). A JSON <c>null</c> reads as empty.</summary>
    public List<ProjectLabelConfig> Labels { get; init => field = value ?? []; } = [];

    /// <summary>The Project's own marker shapes (XD01-511, at most <see cref="ProjectMarkerSymbol.MaxPerProject"/>), named by
    /// <see cref="ProjectStyleOverride.MarkerSymbolId"/> with <see cref="MarkerShape.Custom"/>. A JSON <c>null</c> reads as empty.</summary>
    public List<ProjectMarkerSymbol> MarkerSymbols { get; init => field = value ?? []; } = [];
}
