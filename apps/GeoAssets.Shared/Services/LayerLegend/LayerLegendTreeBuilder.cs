using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// Builds the legend's tree (XD01-504) — source → asset type → rules / classification classes — from the pool's sources and
/// a <see cref="ProjectLayerScope"/> (<c>null</c> = no overrides). Pure: no provider, no JS.
/// <list type="bullet">
///   <item>An asset type's scope entries are those of its source's tenant (<see cref="LayerLegendTenant.Same"/>) whose
///   <see cref="ProjectLayerOverride.LayerId"/> is its id.</item>
///   <item>Asset types are listed in draw order: effective <see cref="ProjectLayerOverride.SortOrder"/> descending (no
///   override = 0, as the map takes it), ties in provider order. On a tiled map the style draws point layers of equal
///   order densest type first (XD01-632, by the server-calibrated vector zooms the legend can't see), so for ties the
///   legend's order can differ from the map's.</item>
///   <item>Rules are listed by effective priority (<see cref="ProjectRuleOverride.PriorityOverride"/>, else
///   <see cref="LayerRule.Priority"/>), ties by their own priority then provider order.</item>
/// </list>
/// </summary>
public static class LayerLegendTreeBuilder
{
    /// <summary>The legend tree of <paramref name="sources"/> under <paramref name="scope"/>.</summary>
    public static IReadOnlyList<LayerLegendSourceNode> Build(IReadOnlyList<LayerLegendSourceInput> sources, ProjectLayerScope? scope)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return [.. sources.Select(source => BuildSource(source, scope))];
    }

    /// <summary>The effective draw order of <paramref name="assetTypeId"/> in <paramref name="scope"/> (no override = 0).</summary>
    public static int SortOrderOf(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId) =>
        FindLayerOverride(scope, tenantDomain, assetTypeId)?.SortOrder ?? 0;

    /// <summary>The scope's override of an asset type, or <c>null</c>.</summary>
    public static ProjectLayerOverride? FindLayerOverride(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId) =>
        scope?.Overrides.FirstOrDefault(o => o.LayerId == assetTypeId && LayerLegendTenant.Same(o.TenantDomain, tenantDomain));

    /// <summary>The scope's override of a rule, or <c>null</c>.</summary>
    public static ProjectRuleOverride? FindRuleOverride(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, Guid ruleId) =>
        scope?.RuleOverrides.FirstOrDefault(o =>
            o.RuleId == ruleId && o.AssetTypeId == assetTypeId && LayerLegendTenant.Same(o.TenantDomain, tenantDomain));

    /// <summary>The scope's classification of an asset type, or <c>null</c>.</summary>
    public static ProjectClassificationScheme? FindClassification(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId) =>
        scope?.Classifications.FirstOrDefault(c => c.AssetTypeId == assetTypeId && LayerLegendTenant.Same(c.TenantDomain, tenantDomain));

    private static LayerLegendSourceNode BuildSource(LayerLegendSourceInput source, ProjectLayerScope? scope)
    {
        var tenant = LayerLegendTenant.Normalize(source.TenantDomain);
        var assetTypes = source.AssetTypes
            .Select((type, index) => (Node: BuildAssetType(type, source, tenant, scope), Index: index))
            .OrderByDescending(x => x.Node.SortOrder)
            .ThenBy(x => x.Index)
            .Select(x => x.Node)
            .ToList();
        return new LayerLegendSourceNode(
            source.EntryId, source.Name, source.Kind, tenant, source.IsEnabled, assetTypes, source.MergedEntryIds);
    }

    private static LayerLegendAssetTypeNode BuildAssetType(
        AssetType type, LayerLegendSourceInput source, string? tenant, ProjectLayerScope? scope)
    {
        var layerOverride = FindLayerOverride(scope, tenant, type.Id);
        var swatch = LayerLegendSwatches.Overlay(LayerLegendSwatches.ForAssetType(type, source.Layers), layerOverride?.Style, scope?.MarkerSymbols);
        var rules = source.Rules
            .Where(r => r.AssetTypeId == type.Id)
            .Select((rule, index) => (Node: BuildRule(rule, type, source, tenant, scope, swatch), Rule: rule, Index: index))
            .OrderBy(x => x.Node.Priority)
            .ThenBy(x => x.Rule.Priority)
            .ThenBy(x => x.Index)
            .Select(x => x.Node)
            .ToList();
        var scheme = FindClassification(scope, tenant, type.Id);
        var classes = scheme is null ? [] : BuildClasses(scheme, tenant, type.Id, swatch);

        return new LayerLegendAssetTypeNode(
            tenant,
            type,
            layerOverride?.SortOrder ?? 0,
            layerOverride?.Visible ?? true,
            layerOverride?.Selectable ?? true,
            layerOverride is not null,
            LayerLegendSwatches.Changes(layerOverride?.Style),
            swatch,
            rules,
            scheme,
            classes,
            scope?.Labels.Any(l => l.AssetTypeId == type.Id && LayerLegendTenant.Same(l.TenantDomain, tenant)) == true);
    }

    private static LayerLegendRuleNode BuildRule(
        LayerRule rule, AssetType type, LayerLegendSourceInput source, string? tenant, ProjectLayerScope? scope, LayerLegendSwatch typeSwatch)
    {
        var ruleOverride = FindRuleOverride(scope, tenant, rule.AssetTypeId, rule.Id);
        var layerOverride = FindLayerOverride(scope, tenant, rule.AssetTypeId);
        var baseSwatch = LayerLegendSwatches.ForRule(rule, source.Layers, typeSwatch, type);
        var swatch = LayerLegendSwatches.Overlay(
            LayerLegendSwatches.Overlay(baseSwatch, layerOverride?.Style, scope?.MarkerSymbols), ruleOverride?.StyleOverride, scope?.MarkerSymbols);
        if (swatch.Geometry is null) swatch = swatch with { Geometry = typeSwatch.Geometry };

        return new LayerLegendRuleNode(
            tenant,
            rule.AssetTypeId,
            rule.Id,
            source.Layers.FirstOrDefault(l => l.Id == rule.LayerId)?.Name ?? string.Empty,
            ConditionSummary(rule),
            ruleOverride?.PriorityOverride ?? rule.Priority,
            ruleOverride?.Visible ?? true,
            ruleOverride?.Selectable ?? true,
            ruleOverride is not null,
            LayerLegendSwatches.Changes(ruleOverride?.StyleOverride),
            swatch);
    }

    private static List<LayerLegendClassNode> BuildClasses(
        ProjectClassificationScheme scheme, string? tenant, Guid assetTypeId, LayerLegendSwatch typeSwatch) =>
        [.. scheme.Classes.Select((cls, index) => new LayerLegendClassNode(
            tenant,
            assetTypeId,
            index,
            cls.Label,
            cls.Count,
            cls.Visible,
            cls.Selectable,
            LayerLegendSwatches.ForClass(typeSwatch, scheme, index)))];

    /// <summary>The conditions of <paramref name="rule"/> as text: <c>attribute op value</c> joined by <c> AND </c>.</summary>
    public static string ConditionSummary(LayerRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return string.Join(" AND ", rule.Conditions.Select(c => $"{c.Attribute} {OperatorSymbol(c.Operator)} {c.Value}"));
    }

    private static string OperatorSymbol(LayerRuleOperator op) => op switch
    {
        LayerRuleOperator.Equals => "=",
        LayerRuleOperator.NotEquals => "≠",
        LayerRuleOperator.GreaterThanOrEqual => "≥",
        LayerRuleOperator.LessThanOrEqual => "≤",
        _ => op.ToString(),
    };
}
