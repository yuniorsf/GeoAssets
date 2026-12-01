using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// The part of a <see cref="ProjectLayerScope"/> that applies to the features of one tenant domain (XD01-503): its
/// <see cref="ProjectLayerOverride"/>s by asset type, <see cref="ProjectRuleOverride"/>s by rule and
/// <see cref="ProjectClassificationScheme"/>s by asset type — <c>null</c>/blank the shared kernel's, else a silo's host
/// name, matched ignoring case. A <see cref="ProjectLayerOverride.LayerId"/> names the map layer the legend lists — the
/// asset type (the tile style's <c>source-layer</c>), not a style <see cref="Layer"/>. When an id appears twice, the first
/// entry wins. Its <see cref="MarkerSymbols"/> (XD01-511) are the whole scope's — a Project shape is usable by any tenant.
/// </summary>
public sealed class TenantLayerScope
{
    private TenantLayerScope(
        Dictionary<Guid, ProjectLayerOverride> layers,
        Dictionary<Guid, ProjectRuleOverride> rules,
        Dictionary<Guid, ProjectClassificationScheme> classifications,
        IReadOnlyList<ProjectMarkerSymbol> markerSymbols)
    {
        Layers = layers;
        Rules = rules;
        Classifications = classifications;
        MarkerSymbols = markerSymbols;
    }

    /// <summary>The layer (asset type) overrides, by asset type id.</summary>
    public IReadOnlyDictionary<Guid, ProjectLayerOverride> Layers { get; }

    /// <summary>The rule overrides, by rule id.</summary>
    public IReadOnlyDictionary<Guid, ProjectRuleOverride> Rules { get; }

    /// <summary>The classifications, by asset type id.</summary>
    public IReadOnlyDictionary<Guid, ProjectClassificationScheme> Classifications { get; }

    /// <summary>The Project's marker shape library (XD01-511, <see cref="ProjectLayerScope.MarkerSymbols"/>).</summary>
    public IReadOnlyList<ProjectMarkerSymbol> MarkerSymbols { get; }

    /// <summary>
    /// The entries of <paramref name="scope"/> for <paramref name="tenantDomain"/>; <c>null</c> when it has none (a
    /// <c>null</c> scope included), so a caller can keep its unscoped path.
    /// </summary>
    public static TenantLayerScope? For(ProjectLayerScope? scope, string? tenantDomain)
    {
        if (scope is null) return null;

        var layers = new Dictionary<Guid, ProjectLayerOverride>();
        foreach (var entry in scope.Overrides.Where(o => SameTenant(o.TenantDomain, tenantDomain)))
            layers.TryAdd(entry.LayerId, entry);

        var rules = new Dictionary<Guid, ProjectRuleOverride>();
        foreach (var entry in scope.RuleOverrides.Where(o => SameTenant(o.TenantDomain, tenantDomain)))
            rules.TryAdd(entry.RuleId, entry);

        var classifications = new Dictionary<Guid, ProjectClassificationScheme>();
        foreach (var entry in scope.Classifications.Where(c => SameTenant(c.TenantDomain, tenantDomain)))
            classifications.TryAdd(entry.AssetTypeId, entry);

        return layers.Count == 0 && rules.Count == 0 && classifications.Count == 0
            ? null
            : new TenantLayerScope(layers, rules, classifications, scope.MarkerSymbols);
    }

    /// <summary>Whether two tenant domains are the same: both blank (the kernel's), or equal ignoring case.</summary>
    public static bool SameTenant(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a)
            ? string.IsNullOrWhiteSpace(b)
            : !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="rules"/> with each overridden rule's <see cref="ProjectRuleOverride.PriorityOverride"/> as its
    /// <see cref="LayerRule.Priority"/> (copies — the provider's rules are never changed); the same list when none is.
    /// </summary>
    public IReadOnlyList<LayerRule> WithPriorities(IReadOnlyList<LayerRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (!rules.Any(r => PriorityOf(r) != r.Priority)) return rules;

        return [.. rules.Select(r => PriorityOf(r) == r.Priority ? r : new LayerRule
        {
            Id = r.Id,
            AssetTypeId = r.AssetTypeId,
            LayerId = r.LayerId,
            Priority = PriorityOf(r),
            Conditions = r.Conditions,
        })];
    }

    /// <summary>The priority <paramref name="rule"/> is evaluated at: its override's, else its own.</summary>
    public int PriorityOf(LayerRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return Rules.TryGetValue(rule.Id, out var o) && o.PriorityOverride is { } priority ? priority : rule.Priority;
    }
}
