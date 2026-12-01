namespace GeoAssets.Core.Models;

/// <summary>
/// Layer visibility/order overrides for a <see cref="Project"/>. Since Project schema v2 (XD01-501) also rule
/// overrides, persisted classifications and labels — every entry scoped by its <c>TenantDomain</c>
/// (<c>null</c> = the shared kernel's, else a distributor silo's host name).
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
}
