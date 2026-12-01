using System.Globalization;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// What <c>GeoAssetsMapLibre.applyProjectLayerScope</c> is given for a <see cref="ProjectLayerScope"/> (XD01-503): one
/// <see cref="MapLibreTileSetScope"/> per tenant domain the scope names, each with the rules its rule overrides need
/// (the tiles carry no rule id, so the map evaluates the rules' conditions itself). A rule override whose rule the client
/// doesn't know is dropped. Since XD01-505 each set also carries its drawn labels (<see cref="MapLibreTileSetScope.Labels"/>),
/// which the map draws as symbol layers in its self-hosted glyphs.
/// </summary>
public sealed record MapLibreLayerScope(IReadOnlyList<MapLibreTileSetScope> TileSets)
{
    /// <summary>
    /// The payload of <paramref name="scope"/>; <c>null</c> for no scope. <paramref name="catalogOf"/> answers, for a tenant
    /// domain (null = the kernel's) and an asset type, that type's rules and the layers they name — null when no provider
    /// on the client serves it.
    /// </summary>
    public static MapLibreLayerScope? Build(
        ProjectLayerScope? scope,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf)
    {
        ArgumentNullException.ThrowIfNull(catalogOf);
        if (scope is null) return null;

        var domains = scope.Overrides.Select(o => o.TenantDomain)
            .Concat(scope.RuleOverrides.Select(o => o.TenantDomain))
            .Concat(scope.Classifications.Select(c => c.TenantDomain))
            .Concat(scope.Labels.Where(IsDrawn).Select(l => l.TenantDomain))
            .Select(KeyOf)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sets = new List<MapLibreTileSetScope>(domains.Count);
        foreach (var key in domains)
        {
            var tenantDomain = key.Length == 0 ? null : key;
            var tenant = TenantLayerScope.For(scope, tenantDomain);
            var labels = LabelsOf(scope, tenantDomain);
            if (tenant is null && labels.Count == 0) continue;
            sets.Add(new MapLibreTileSetScope(
                key,
                tenant is null ? [] : [.. tenant.Layers.Values],
                tenant is null ? [] : RulesOf(tenant, tenantDomain, catalogOf),
                tenant is null ? [] : [.. tenant.Classifications.Values])
            {
                Labels = labels,
            });
        }

        return new MapLibreLayerScope(sets);
    }

    /// <summary>The tile set of a tenant domain: <c>""</c> for the kernel's, else the domain trimmed (the map keys it in
    /// lower case, <c>tileSetKeyOf</c>).</summary>
    public static string KeyOf(string? tenantDomain) =>
        string.IsNullOrWhiteSpace(tenantDomain) ? string.Empty : tenantDomain.Trim();

    /// <summary>
    /// The labels of <paramref name="scope"/> the map draws for <paramref name="tenantDomain"/> (XD01-505): enabled, with
    /// a non-blank <see cref="ProjectLabelConfig.TextField"/>, the first per asset type — in the scope's order.
    /// </summary>
    public static IReadOnlyList<ProjectLabelConfig> LabelsOf(ProjectLayerScope scope, string? tenantDomain)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var seen = new HashSet<Guid>();
        return [.. scope.Labels.Where(l => IsDrawn(l) && TenantLayerScope.SameTenant(l.TenantDomain, tenantDomain) && seen.Add(l.AssetTypeId))];
    }

    private static bool IsDrawn(ProjectLabelConfig label) => label is { Enabled: true } && !string.IsNullOrWhiteSpace(label.TextField);

    private static List<MapLibreRuleScope> RulesOf(
        TenantLayerScope tenant,
        string? tenantDomain,
        Func<string?, Guid, (IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers)?> catalogOf)
    {
        var rules = new List<MapLibreRuleScope>();
        foreach (var assetTypeId in tenant.Rules.Values.Select(r => r.AssetTypeId).Distinct())
        {
            if (catalogOf(tenantDomain, assetTypeId) is not { } catalog) continue;

            var ordered = catalog.Rules
                .Where(r => r.AssetTypeId == assetTypeId)
                .Select((rule, index) => (Rule: rule, Index: index))
                .OrderBy(r => tenant.PriorityOf(r.Rule))
                .ThenBy(r => r.Index)
                .Select(r => r.Rule)
                .ToList();
            var priorityChanged = ordered.Any(r => tenant.PriorityOf(r) != r.Priority);

            rules.AddRange(ordered.Select(rule =>
            {
                tenant.Rules.TryGetValue(rule.Id, out var o);
                return new MapLibreRuleScope(
                    AssetTypeId: IdOf(assetTypeId),
                    RuleId: IdOf(rule.Id),
                    Priority: tenant.PriorityOf(rule),
                    PriorityChanged: priorityChanged,
                    Visible: o?.Visible ?? true,
                    Selectable: o?.Selectable ?? true,
                    Style: o?.StyleOverride,
                    Conditions: [.. rule.Conditions.Select(ConditionOf)],
                    LayerColor: catalog.Layers.FirstOrDefault(l => l.Id == rule.LayerId)?.Color);
            }));
        }

        return rules;
    }

    private static MapLibreRuleCondition ConditionOf(LayerRuleCondition condition) => new(
        condition.Attribute,
        condition.Operator switch
        {
            LayerRuleOperator.Equals => "equals",
            LayerRuleOperator.NotEquals => "notEquals",
            LayerRuleOperator.GreaterThanOrEqual => "greaterThanOrEqual",
            LayerRuleOperator.LessThanOrEqual => "lessThanOrEqual",
            _ => "never",
        },
        condition.Value);

    private static string IdOf(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
