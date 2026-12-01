using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The style drawer's isolated working copy (XD01-506) of what a <see cref="ProjectLayerScope"/> says about one asset type as
/// served by one tenant: the asset type's style override, its rules' priorities and style overrides, its classification and
/// its labels — deep copies, edited in place by the drawer, never the scope's own objects. <see cref="MergeInto"/> writes them
/// over the latest scope (so legend changes made meanwhile — visibility, selectability, draw order — are kept) and is what
/// the drawer previews and applies.
/// </summary>
public sealed class LayerStyleDraft
{
    private readonly bool _hadLabel;

    private LayerStyleDraft(
        string? tenantDomain,
        Guid assetTypeId,
        ProjectStyleOverride layerStyle,
        List<LayerStyleRuleDraft> rules,
        ProjectClassificationScheme? classification,
        ProjectLabelConfig? label)
    {
        TenantDomain = tenantDomain;
        AssetTypeId = assetTypeId;
        MarkerSymbols = [];
        LayerStyle = layerStyle;
        Rules = rules;
        Classification = classification;
        _hadLabel = label is not null;
        Label = label ?? new ProjectLabelConfig { TenantDomain = tenantDomain, AssetTypeId = assetTypeId };
    }

    /// <summary>The tenant (normalized, <c>null</c> = the shared kernel).</summary>
    public string? TenantDomain { get; }

    /// <summary>The asset type.</summary>
    public Guid AssetTypeId { get; }

    /// <summary>The asset type's style override, edited in place; every member <c>null</c> = its own style.</summary>
    public ProjectStyleOverride LayerStyle { get; }

    /// <summary>Its catalog rules, in evaluation order (effective priority, then catalog priority, then catalog order).</summary>
    public List<LayerStyleRuleDraft> Rules { get; }

    /// <summary>Its classification; <c>null</c> = none.</summary>
    public ProjectClassificationScheme? Classification { get; set; }

    /// <summary>Its label settings, edited in place (kept in the scope when enabled or when the scope had them).</summary>
    public ProjectLabelConfig Label { get; }

    /// <summary>
    /// The Project's marker shape library (XD01-511) the previews and pickers read — the scope's when the draft was made,
    /// refreshed by the drawer when the library changes. Read only: <see cref="MergeInto"/> keeps the scope's own library.
    /// </summary>
    public IReadOnlyList<ProjectMarkerSymbol> MarkerSymbols { get; set; }

    /// <summary>Whether the draft draws a Project shape (XD01-511) — what Promote leaves as the Project's override.</summary>
    public bool UsesProjectShapes =>
        LayerStyleOverrides.UsesProjectShape(LayerStyle) || Rules.Exists(r => LayerStyleOverrides.UsesProjectShape(r.Style));

    /// <summary>
    /// The draft of <paramref name="assetTypeId"/> as served by <paramref name="tenantDomain"/> in <paramref name="scope"/>
    /// (<c>null</c> = no overrides), with <paramref name="catalogRules"/> (the asset type's rules) as its rules.
    /// </summary>
    public static LayerStyleDraft From(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, IReadOnlyList<LayerRule> catalogRules)
    {
        ArgumentNullException.ThrowIfNull(catalogRules);
        var tenant = LayerLegendTenant.Normalize(tenantDomain);
        var copy = LayerScopeEdits.Clone(scope);
        var layer = LayerLegendTreeBuilder.FindLayerOverride(copy, tenant, assetTypeId);
        var rules = catalogRules
            .Where(r => r.AssetTypeId == assetTypeId)
            .Select((rule, index) =>
            {
                var ruleOverride = LayerLegendTreeBuilder.FindRuleOverride(copy, tenant, assetTypeId, rule.Id);
                return (Draft: new LayerStyleRuleDraft(rule, ruleOverride?.PriorityOverride, LayerStyleOverrides.Copy(ruleOverride?.StyleOverride)), Index: index);
            })
            .OrderBy(x => x.Draft.EffectivePriority)
            .ThenBy(x => x.Draft.Rule.Priority)
            .ThenBy(x => x.Index)
            .Select(x => x.Draft)
            .ToList();
        var label = copy.Labels.FirstOrDefault(l => l.AssetTypeId == assetTypeId && LayerLegendTenant.Same(l.TenantDomain, tenant));

        return new LayerStyleDraft(
            tenant,
            assetTypeId,
            LayerStyleOverrides.Copy(layer?.Style),
            rules,
            LayerLegendTreeBuilder.FindClassification(copy, tenant, assetTypeId),
            label)
        {
            MarkerSymbols = copy.MarkerSymbols,
        };
    }

    /// <summary>
    /// Moves the rule <paramref name="ruleId"/> to <paramref name="targetIndex"/> of the evaluation order (0 = first, clamped)
    /// and gives every rule the priority of its new position. Returns whether the rule was found.
    /// </summary>
    public bool MoveRule(Guid ruleId, int targetIndex)
    {
        var order = LayerScopeEdits.Reordered(Rules.Select(r => r.RuleId).ToList(), ruleId, targetIndex);
        if (order is null) return false;

        var byId = Rules.ToDictionary(r => r.RuleId);
        Rules.Clear();
        for (var i = 0; i < order.Count; i++)
        {
            var rule = byId[order[i]];
            rule.PriorityOverride = i;
            Rules.Add(rule);
        }

        return true;
    }

    /// <summary>
    /// After <paramref name="plan"/> was written to the catalog (<see cref="LayerCatalogPromotion"/>): the promoted style
    /// members are dropped from the asset type's and every rule's override (the catalog holds them now; offsets and rotation
    /// stay), the priority overrides too, and each replaced rule's draft follows its replacement.
    /// </summary>
    public void AfterPromotion(LayerCatalogPromotionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        LayerStyleOverrides.ClearCatalogMembers(LayerStyle);
        var replacements = plan.AddRules.ToDictionary(r => r.Id);
        for (var i = 0; i < Rules.Count; i++)
        {
            var rule = Rules[i];
            LayerStyleOverrides.ClearCatalogMembers(rule.Style);
            var catalogRule = plan.RuleIdMap.TryGetValue(rule.RuleId, out var newId) && replacements.TryGetValue(newId, out var replacement)
                ? replacement
                : rule.Rule;
            Rules[i] = new LayerStyleRuleDraft(catalogRule, priorityOverride: null, rule.Style);
        }
    }

    /// <summary>
    /// A new scope: a deep copy of <paramref name="scope"/> (<c>null</c> = empty) with this draft written over it — the asset
    /// type's style, each rule's priority and style (an override left with nothing to say is removed, one needed is created),
    /// the classification and the labels replaced. Visibility, selectability and draw order stay the scope's.
    /// </summary>
    public ProjectLayerScope MergeInto(ProjectLayerScope? scope)
    {
        var copy = LayerScopeEdits.Clone(scope);
        MergeLayerStyle(copy);
        foreach (var rule in Rules) MergeRule(copy, rule);

        copy.Classifications.RemoveAll(c => c.AssetTypeId == AssetTypeId && LayerLegendTenant.Same(c.TenantDomain, TenantDomain));
        if (Classification is { } scheme)
        {
            var stored = LayerScopeEdits.Clone(new ProjectLayerScope { Classifications = [scheme] }).Classifications[0];
            stored.TenantDomain = TenantDomain;
            stored.AssetTypeId = AssetTypeId;
            copy.Classifications.Add(stored);
        }

        copy.Labels.RemoveAll(l => l.AssetTypeId == AssetTypeId && LayerLegendTenant.Same(l.TenantDomain, TenantDomain));
        if (Label.Enabled || _hadLabel)
        {
            var stored = LayerScopeEdits.Clone(new ProjectLayerScope { Labels = [Label] }).Labels[0];
            stored.TenantDomain = TenantDomain;
            stored.AssetTypeId = AssetTypeId;
            stored.RotationField = string.IsNullOrWhiteSpace(stored.RotationField) ? null : stored.RotationField.Trim();
            stored.TextField = stored.TextField.Trim();
            copy.Labels.Add(stored);
        }

        return copy;
    }

    private void MergeLayerStyle(ProjectLayerScope scope)
    {
        var style = LayerStyleOverrides.Normalize(LayerStyle);
        var layer = LayerLegendTreeBuilder.FindLayerOverride(scope, TenantDomain, AssetTypeId);
        if (layer is null)
        {
            if (style is null) return;
            scope.Overrides.Add(new ProjectLayerOverride { TenantDomain = TenantDomain, LayerId = AssetTypeId, Style = style });
            return;
        }

        layer.Style = style;
        if (layer is { Visible: true, Selectable: true, SortOrder: 0, Style: null }) scope.Overrides.Remove(layer);
    }

    private void MergeRule(ProjectLayerScope scope, LayerStyleRuleDraft rule)
    {
        var style = LayerStyleOverrides.Normalize(rule.Style);
        var existing = LayerLegendTreeBuilder.FindRuleOverride(scope, TenantDomain, AssetTypeId, rule.RuleId);
        if (existing is null)
        {
            if (style is null && rule.PriorityOverride is null) return;
            scope.RuleOverrides.Add(new ProjectRuleOverride
            {
                TenantDomain = TenantDomain,
                AssetTypeId = AssetTypeId,
                RuleId = rule.RuleId,
                PriorityOverride = rule.PriorityOverride,
                StyleOverride = style,
            });
            return;
        }

        existing.StyleOverride = style;
        existing.PriorityOverride = rule.PriorityOverride;
        if (existing is { Visible: true, Selectable: true, PriorityOverride: null, StyleOverride: null })
            scope.RuleOverrides.Remove(existing);
    }
}
