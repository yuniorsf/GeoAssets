namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>A <see cref="Core.Models.LayerRule"/> of an asset type in the legend (XD01-504), in effective priority order.</summary>
/// <param name="TenantDomain">The silo's host name; <c>null</c> = the shared kernel.</param>
/// <param name="AssetTypeId">The rule's asset type.</param>
/// <param name="RuleId">The rule.</param>
/// <param name="LayerName">The name of the rule's layer (empty when it no longer exists).</param>
/// <param name="ConditionSummary">The rule's conditions as text (<c>attribute = value AND …</c>); empty = matches every feature.</param>
/// <param name="Priority">The effective priority (the scope's <see cref="Core.Models.ProjectRuleOverride.PriorityOverride"/>, else the rule's own).</param>
/// <param name="Visible">Whether its features are drawn.</param>
/// <param name="Selectable">Whether its features can be selected.</param>
/// <param name="HasOverride">Whether the scope holds an override of this rule.</param>
/// <param name="HasStyleOverride">Whether that override changes the rule's style.</param>
/// <param name="Swatch">The rule's effective style.</param>
public sealed record LayerLegendRuleNode(
    string? TenantDomain,
    Guid AssetTypeId,
    Guid RuleId,
    string LayerName,
    string ConditionSummary,
    int Priority,
    bool Visible,
    bool Selectable,
    bool HasOverride,
    bool HasStyleOverride,
    LayerLegendSwatch Swatch)
{
    /// <summary>Whether the rule is locally customized — its style, visibility or selectability (a priority alone is not).</summary>
    public bool IsCustomized => HasStyleOverride || !Visible || !Selectable;

    /// <summary>The hook key of this rule.</summary>
    public LayerLegendItemKey Key => new(TenantDomain, AssetTypeId, RuleId);
}
