using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// "Promote to global catalog" (XD01-506): what a style draft becomes in the catalog every Project and user sees. Pure — it
/// plans the writes (<see cref="Plan"/>); <see cref="ILayerCatalogWriter"/> makes them.
/// <list type="bullet">
///   <item>Only what a catalog <see cref="Layer"/> holds is promoted: color, fill, fill opacity, weight, radius, dash and icon.
///   Offsets and rotation have no catalog member and stay Project overrides; so do visibility, selectability, the
///   classification and the labels.</item>
///   <item>A rule whose style changes (its own override, or the asset type's laid over every rule as the map does) is replaced
///   by a new rule on a new layer — its layer's style with the overrides over it — keeping its conditions; a rule whose
///   priority alone changes is replaced on its own layer.</item>
///   <item>A changed asset-type style also adds a catch-all rule (no conditions) evaluated last, on a new layer of the asset
///   type's default style with the override over it: the catalog cannot change <see cref="AssetType.DefaultLayerId"/>
///   (<c>AddAssetType</c> ignores an existing id), and a rule matching every feature the other rules miss is the same
///   fallback.</item>
///   <item>The asset type's zoom range is not promoted: the catalog API has no asset-type update.</item>
/// </list>
/// </summary>
public static class LayerCatalogPromotion
{
    /// <summary>The permissions the catalog writes need on the server (add: <c>features:edit</c>; delete: <c>features:delete</c>).</summary>
    public static IReadOnlyList<string> RequiredPermissions { get; } = ["features:edit", "features:delete"];

    /// <summary>The catalog writes promoting <paramref name="draft"/> on <paramref name="source"/>.</summary>
    public static LayerCatalogPromotionPlan Plan(LayerStyleSource source, LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(draft);
        var assetType = source.AssetType;
        var typeStyle = draft.LayerStyle;
        var typeChanges = LayerStyleOverrides.ChangesCatalogMembers(typeStyle);
        var defaultLayer = source.Layers.FirstOrDefault(l => l.Id == assetType.DefaultLayerId) ?? DefaultLayer(assetType);

        var addLayers = new List<Layer>();
        var addRules = new List<LayerRule>();
        var deleteRules = new List<Guid>();
        var map = new Dictionary<Guid, Guid>();
        foreach (var ruleDraft in draft.Rules)
        {
            var rule = ruleDraft.Rule;
            var styleChanges = typeChanges || LayerStyleOverrides.ChangesCatalogMembers(ruleDraft.Style);
            var priorityChanges = ruleDraft.PriorityOverride is { } priority && priority != rule.Priority;
            if (!styleChanges && !priorityChanges) continue;

            var layerId = rule.LayerId;
            if (styleChanges)
            {
                var baseLayer = source.Layers.FirstOrDefault(l => l.Id == rule.LayerId) ?? defaultLayer;
                var layer = Styled(baseLayer, assetType, typeStyle, ruleDraft.Style);
                addLayers.Add(layer);
                layerId = layer.Id;
            }

            var replacement = new LayerRule
            {
                AssetTypeId = assetType.Id,
                LayerId = layerId,
                Priority = ruleDraft.EffectivePriority,
                Conditions = [.. rule.Conditions.Select(c => new LayerRuleCondition { Attribute = c.Attribute, Operator = c.Operator, Value = c.Value })],
            };
            addRules.Add(replacement);
            deleteRules.Add(rule.Id);
            map[rule.Id] = replacement.Id;
        }

        if (typeChanges)
        {
            var fallback = Styled(defaultLayer, assetType, typeStyle, ruleStyle: null);
            addLayers.Add(fallback);
            var last = draft.Rules.Count == 0 ? -1 : draft.Rules.Max(r => r.EffectivePriority);
            addRules.Add(new LayerRule { AssetTypeId = assetType.Id, LayerId = fallback.Id, Priority = last + 1 });
        }

        return new LayerCatalogPromotionPlan(addLayers, addRules, deleteRules, map);
    }

    /// <summary>
    /// A copy of <paramref name="scope"/> whose rule overrides of the asset type name the replacements of <paramref name="map"/>
    /// instead of the replaced rules (so their visibility and selectability follow them).
    /// </summary>
    public static ProjectLayerScope RemapScope(
        ProjectLayerScope? scope, string? tenantDomain, Guid assetTypeId, IReadOnlyDictionary<Guid, Guid> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var copy = LayerScopeEdits.Clone(scope);
        foreach (var rule in copy.RuleOverrides.Where(r => r.AssetTypeId == assetTypeId && LayerLegendTenant.Same(r.TenantDomain, tenantDomain)))
        {
            if (map.TryGetValue(rule.RuleId, out var replacement)) rule.RuleId = replacement;
        }

        return copy;
    }

    /// <summary>The layer an asset type without a default layer is drawn with (its color, 3 px, radius 8, 35 % fill).</summary>
    public static Layer DefaultLayer(AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return new Layer
        {
            Name = assetType.Name,
            GeometryType = assetType.AllowedGeometryType ?? GeometryType.Polygon,
            Color = assetType.Color,
            FillColor = assetType.Color,
            FillOpacity = 0.35,
            Weight = 3,
            Radius = 8,
        };
    }

    /// <summary>A new layer: <paramref name="baseLayer"/>'s style with <paramref name="typeStyle"/>, then <paramref name="ruleStyle"/>, over it.</summary>
    public static Layer Styled(Layer baseLayer, AssetType assetType, ProjectStyleOverride? typeStyle, ProjectStyleOverride? ruleStyle)
    {
        ArgumentNullException.ThrowIfNull(baseLayer);
        ArgumentNullException.ThrowIfNull(assetType);
        return new Layer
        {
            Name = $"{assetType.Name} · {baseLayer.Name}",
            GeometryType = baseLayer.GeometryType,
            Color = Pick(ruleStyle?.Color, typeStyle?.Color) ?? baseLayer.Color,
            FillColor = Pick(ruleStyle?.FillColor, typeStyle?.FillColor) ?? baseLayer.FillColor,
            FillOpacity = ruleStyle?.FillOpacity ?? typeStyle?.FillOpacity ?? baseLayer.FillOpacity,
            Weight = ruleStyle?.Weight ?? typeStyle?.Weight ?? baseLayer.Weight,
            Radius = ruleStyle?.Radius ?? typeStyle?.Radius ?? baseLayer.Radius,
            DashArray = ruleStyle?.DashArray is { } ruleDash ? Blank(ruleDash)
                : typeStyle?.DashArray is { } typeDash ? Blank(typeDash) : baseLayer.DashArray,
            IconUrl = Pick(ruleStyle?.IconUrl, typeStyle?.IconUrl) ?? baseLayer.IconUrl,
            MarkerShape = MarkerShapes.Catalog(ruleStyle?.MarkerShape) ?? MarkerShapes.Catalog(typeStyle?.MarkerShape) ?? baseLayer.MarkerShape,
            IconTint = ruleStyle?.IconTint ?? typeStyle?.IconTint ?? baseLayer.IconTint,
        };
    }

    private static string? Pick(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : !string.IsNullOrWhiteSpace(second) ? second.Trim() : null;

    private static string? Blank(string dash) => string.IsNullOrWhiteSpace(dash) ? null : dash.Trim();
}
