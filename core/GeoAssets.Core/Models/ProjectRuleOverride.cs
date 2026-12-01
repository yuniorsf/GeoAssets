namespace GeoAssets.Core.Models;

/// <summary>
/// Project-local override of one <see cref="LayerRule"/> (Project schema v2, XD01-501): its visibility, selectability,
/// evaluation priority and style, for the rule as served by <see cref="TenantDomain"/>.
/// </summary>
public sealed class ProjectRuleOverride
{
    /// <summary>The distributor silo the rule belongs to (a host name such as <c>coelba.local</c>, matched ignoring
    /// case); <c>null</c> = the shared kernel's.</summary>
    public string? TenantDomain { get; set; }

    /// <summary>The <see cref="LayerRule.AssetTypeId"/> of the overridden rule.</summary>
    public Guid AssetTypeId { get; set; }

    /// <summary>The overridden <see cref="LayerRule.Id"/>.</summary>
    public Guid RuleId { get; set; }

    /// <summary>Whether features styled by this rule are drawn. Defaults to <c>true</c>.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Whether features styled by this rule can be clicked/selected. Defaults to <c>true</c>.</summary>
    public bool Selectable { get; set; } = true;

    /// <summary>Replaces <see cref="LayerRule.Priority"/> (lower = evaluated first); <c>null</c> keeps the rule's own.</summary>
    public int? PriorityOverride { get; set; }

    /// <summary>Style laid over the rule's <see cref="Layer"/>; <c>null</c> keeps the layer's style.</summary>
    public ProjectStyleOverride? StyleOverride { get; set; }
}
