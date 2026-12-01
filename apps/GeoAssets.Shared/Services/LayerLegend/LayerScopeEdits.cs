using System.Text.Json;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// The legend's edits of a <see cref="ProjectLayerScope"/> (XD01-504). Each is an immutable update: it returns a new scope —
/// a deep copy of the one given (<c>null</c> = empty) with the change — and never touches the one given, so the result can be
/// handed to <see cref="Core.Interfaces.IProjectSessionService.SetLayerScope"/>. Every entry written carries the tenant
/// normalized (<see cref="LayerLegendTenant.Normalize"/>) and an asset type's <see cref="ProjectLayerOverride.LayerId"/> is
/// the asset type's id; an override created to hold one change keeps every other member at its inherited value (visible,
/// selectable, draw order 0, no style).
/// </summary>
public static class LayerScopeEdits
{
    private static readonly JsonSerializerOptions CloneOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>A deep copy of <paramref name="scope"/>; an empty scope for <c>null</c>.</summary>
    public static ProjectLayerScope Clone(ProjectLayerScope? scope) =>
        scope is null
            ? new ProjectLayerScope()
            : JsonSerializer.Deserialize<ProjectLayerScope>(JsonSerializer.Serialize(scope, CloneOptions), CloneOptions)
              ?? new ProjectLayerScope();

    /// <summary>Shows or hides an asset type.</summary>
    public static ProjectLayerScope SetAssetTypeVisible(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, bool visible)
    {
        var copy = Clone(scope);
        LayerOverride(copy, tenantDomain, assetTypeId).Visible = visible;
        return copy;
    }

    /// <summary>Makes an asset type's features selectable or not.</summary>
    public static ProjectLayerScope SetAssetTypeSelectable(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, bool selectable)
    {
        var copy = Clone(scope);
        LayerOverride(copy, tenantDomain, assetTypeId).Selectable = selectable;
        return copy;
    }

    /// <summary>Shows or hides the features a rule styles.</summary>
    public static ProjectLayerScope SetRuleVisible(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, Guid ruleId, bool visible)
    {
        var copy = Clone(scope);
        RuleOverride(copy, tenantDomain, assetTypeId, ruleId).Visible = visible;
        return copy;
    }

    /// <summary>Makes the features a rule styles selectable or not.</summary>
    public static ProjectLayerScope SetRuleSelectable(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, Guid ruleId, bool selectable)
    {
        var copy = Clone(scope);
        RuleOverride(copy, tenantDomain, assetTypeId, ruleId).Selectable = selectable;
        return copy;
    }

    /// <summary>Shows or hides a classification class; the scope unchanged (copied) when the asset type has no such class.</summary>
    public static ProjectLayerScope SetClassVisible(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, int classIndex, bool visible)
    {
        var copy = Clone(scope);
        if (FindClass(copy, tenantDomain, assetTypeId, classIndex) is { } cls) cls.Visible = visible;
        return copy;
    }

    /// <summary>Makes a classification class's features selectable or not; unchanged (copied) without such a class.</summary>
    public static ProjectLayerScope SetClassSelectable(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, int classIndex, bool selectable)
    {
        var copy = Clone(scope);
        if (FindClass(copy, tenantDomain, assetTypeId, classIndex) is { } cls) cls.Selectable = selectable;
        return copy;
    }

    /// <summary>
    /// Moves an asset type of <paramref name="source"/> to <paramref name="targetIndex"/> of its draw order (0 = drawn on top,
    /// clamped to the list) and writes every asset type of the source a <see cref="ProjectLayerOverride.SortOrder"/> from its new
    /// position: the topmost the source's count, the last 1 — above every asset type without an order (0).
    /// </summary>
    public static ProjectLayerScope MoveAssetType(ProjectLayerScope? scope, LayerLegendSourceNode source, Guid assetTypeId, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(source);
        var order = Reordered(source.AssetTypes.Select(t => t.AssetTypeId).ToList(), assetTypeId, targetIndex);
        var copy = Clone(scope);
        if (order is null) return copy;

        for (var i = 0; i < order.Count; i++)
            LayerOverride(copy, source.TenantDomain, order[i]).SortOrder = order.Count - i;
        return copy;
    }

    /// <summary>
    /// Moves a rule of <paramref name="assetType"/> to <paramref name="targetIndex"/> of its evaluation order (0 = evaluated
    /// first, clamped to the list) and writes every rule of the asset type a <see cref="ProjectRuleOverride.PriorityOverride"/>
    /// equal to its new position.
    /// </summary>
    public static ProjectLayerScope MoveRule(ProjectLayerScope? scope, LayerLegendAssetTypeNode assetType, Guid ruleId, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        var order = Reordered(assetType.Rules.Select(r => r.RuleId).ToList(), ruleId, targetIndex);
        var copy = Clone(scope);
        if (order is null) return copy;

        for (var i = 0; i < order.Count; i++)
            RuleOverride(copy, assetType.TenantDomain, assetType.AssetTypeId, order[i]).PriorityOverride = i;
        return copy;
    }

    /// <summary>
    /// Whether the asset type is soloed: it is visible and every other asset type of <paramref name="sources"/> is hidden.
    /// </summary>
    public static bool IsSolo(IReadOnlyList<LayerLegendSourceNode> sources, string? tenantDomain, Guid assetTypeId)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var all = sources.SelectMany(s => s.AssetTypes).ToList();
        return all.Any(t => IsSame(t, tenantDomain, assetTypeId) && t.Visible)
            && all.Where(t => !IsSame(t, tenantDomain, assetTypeId)).All(t => !t.Visible);
    }

    /// <summary>
    /// "Solo this layer": shows the asset type and hides every other asset type of <paramref name="sources"/>; when it already is
    /// soloed (<see cref="IsSolo"/>), shows every asset type again instead.
    /// </summary>
    public static ProjectLayerScope Solo(
        ProjectLayerScope? scope, IReadOnlyList<LayerLegendSourceNode> sources, string? tenantDomain, Guid assetTypeId)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var unsolo = IsSolo(sources, tenantDomain, assetTypeId);
        var copy = Clone(scope);
        foreach (var type in sources.SelectMany(s => s.AssetTypes))
        {
            var visible = unsolo || IsSame(type, tenantDomain, assetTypeId);
            if (type.Visible != visible || FindLayer(copy, type.TenantDomain, type.AssetTypeId) is not null)
                LayerOverride(copy, type.TenantDomain, type.AssetTypeId).Visible = visible;
        }

        return copy;
    }

    /// <summary>
    /// "Reset to inherited style" of an asset type: drops its style, visibility and selectability overrides, its rules', its
    /// classification and its label. Its draw order and its rules' priorities stay (they are the legend's order, not a style); an override
    /// left with nothing else is removed.
    /// </summary>
    public static ProjectLayerScope ResetAssetType(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId)
    {
        var copy = Clone(scope);
        if (FindLayer(copy, tenantDomain, assetTypeId) is { } layer)
        {
            if (layer.SortOrder == 0) copy.Overrides.Remove(layer);
            else ResetMembers(layer);
        }

        foreach (var rule in copy.RuleOverrides.Where(r => r.AssetTypeId == assetTypeId && LayerLegendTenant.Same(r.TenantDomain, tenantDomain)).ToList())
            ResetRuleOverride(copy, rule);

        copy.Classifications.RemoveAll(c => c.AssetTypeId == assetTypeId && LayerLegendTenant.Same(c.TenantDomain, tenantDomain));
        copy.Labels.RemoveAll(l => l.AssetTypeId == assetTypeId && LayerLegendTenant.Same(l.TenantDomain, tenantDomain));
        return copy;
    }

    /// <summary>"Reset to inherited style" of a rule: drops its style, visibility and selectability overrides (its priority stays).</summary>
    public static ProjectLayerScope ResetRule(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, Guid ruleId)
    {
        var copy = Clone(scope);
        if (FindRule(copy, tenantDomain, assetTypeId, ruleId) is { } rule) ResetRuleOverride(copy, rule);
        return copy;
    }

    /// <summary>Resets a classification class to visible and selectable.</summary>
    public static ProjectLayerScope ResetClass(ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, int classIndex)
    {
        var copy = Clone(scope);
        if (FindClass(copy, tenantDomain, assetTypeId, classIndex) is { } cls)
        {
            cls.Visible = true;
            cls.Selectable = true;
        }

        return copy;
    }

    /// <summary>
    /// Adds <paramref name="symbol"/> to the Project's marker shape library (XD01-511), or replaces the shape of the same id
    /// in place (a rename, or a new outline — a new version, so the map draws the new image). Adding a shape to a library
    /// that already holds <see cref="ProjectMarkerSymbol.MaxPerProject"/> leaves it unchanged (copied).
    /// </summary>
    public static ProjectLayerScope UpsertMarkerSymbol(ProjectLayerScope? scope, ProjectMarkerSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        var copy = Clone(scope);
        var stored = Clone(new ProjectLayerScope { MarkerSymbols = [symbol] }).MarkerSymbols[0];
        var index = copy.MarkerSymbols.FindIndex(s => s.Id == symbol.Id);
        if (index >= 0) copy.MarkerSymbols[index] = stored;
        else if (copy.MarkerSymbols.Count < ProjectMarkerSymbol.MaxPerProject) copy.MarkerSymbols.Add(stored);
        return copy;
    }

    /// <summary>
    /// Removes the shape <paramref name="symbolId"/> from the library (XD01-511); every style override that drew it
    /// (<see cref="ProjectMarkerSymbols.UsesOf"/>, any tenant) draws a circle instead.
    /// </summary>
    public static ProjectLayerScope RemoveMarkerSymbol(ProjectLayerScope? scope, Guid symbolId)
    {
        var copy = Clone(scope);
        copy.MarkerSymbols.RemoveAll(s => s.Id == symbolId);
        foreach (var style in copy.Overrides.Select(o => o.Style).Concat(copy.RuleOverrides.Select(o => o.StyleOverride)))
        {
            if (!ProjectMarkerSymbols.Uses(style, symbolId)) continue;
            style!.MarkerShape = MarkerShape.Circle;
            style.MarkerSymbolId = null;
        }

        return copy;
    }

    /// <summary><paramref name="ids"/> with <paramref name="id"/> moved to <paramref name="targetIndex"/>; <c>null</c> without it.</summary>
    internal static List<Guid>? Reordered(List<Guid> ids, Guid id, int targetIndex)
    {
        var from = ids.IndexOf(id);
        if (from < 0) return null;
        ids.RemoveAt(from);
        ids.Insert(Math.Clamp(targetIndex, 0, ids.Count), id);
        return ids;
    }

    private static bool IsSame(LayerLegendAssetTypeNode type, string? tenantDomain, Guid assetTypeId) =>
        type.AssetTypeId == assetTypeId && LayerLegendTenant.Same(type.TenantDomain, tenantDomain);

    private static void ResetMembers(ProjectLayerOverride layer)
    {
        layer.Visible = true;
        layer.Selectable = true;
        layer.Style = null;
    }

    private static void ResetRuleOverride(ProjectLayerScope scope, ProjectRuleOverride rule)
    {
        if (rule.PriorityOverride is null)
        {
            scope.RuleOverrides.Remove(rule);
            return;
        }

        rule.Visible = true;
        rule.Selectable = true;
        rule.StyleOverride = null;
    }

    private static ProjectLayerOverride? FindLayer(ProjectLayerScope scope, string? tenantDomain, Guid assetTypeId) =>
        LayerLegendTreeBuilder.FindLayerOverride(scope, tenantDomain, assetTypeId);

    private static ProjectRuleOverride? FindRule(ProjectLayerScope scope, string? tenantDomain, Guid assetTypeId, Guid ruleId) =>
        LayerLegendTreeBuilder.FindRuleOverride(scope, tenantDomain, assetTypeId, ruleId);

    private static ProjectClassificationClass? FindClass(ProjectLayerScope scope, string? tenantDomain, Guid assetTypeId, int classIndex) =>
        LayerLegendTreeBuilder.FindClassification(scope, tenantDomain, assetTypeId) is { } scheme
        && classIndex >= 0 && classIndex < scheme.Classes.Count
            ? scheme.Classes[classIndex]
            : null;

    private static ProjectLayerOverride LayerOverride(ProjectLayerScope scope, string? tenantDomain, Guid assetTypeId)
    {
        if (FindLayer(scope, tenantDomain, assetTypeId) is { } existing) return existing;
        var created = new ProjectLayerOverride
        {
            TenantDomain = LayerLegendTenant.Normalize(tenantDomain),
            LayerId = assetTypeId,
            Visible = true,
            Selectable = true,
            SortOrder = 0,
        };
        scope.Overrides.Add(created);
        return created;
    }

    private static ProjectRuleOverride RuleOverride(ProjectLayerScope scope, string? tenantDomain, Guid assetTypeId, Guid ruleId)
    {
        if (FindRule(scope, tenantDomain, assetTypeId, ruleId) is { } existing) return existing;
        var created = new ProjectRuleOverride
        {
            TenantDomain = LayerLegendTenant.Normalize(tenantDomain),
            AssetTypeId = assetTypeId,
            RuleId = ruleId,
        };
        scope.RuleOverrides.Add(created);
        return created;
    }
}
