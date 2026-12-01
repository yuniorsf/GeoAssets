using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The swatches the style drawer previews (XD01-506), resolved from a source and a draft the way the legend and the map
/// resolve them under a scope (<see cref="LayerLegendSwatches"/>, XD01-503/504). Pure.
/// </summary>
public static class LayerStylePreview
{
    /// <summary>The asset type's own style (no override): what its fields inherit.</summary>
    public static LayerLegendSwatch TypeBase(LayerStyleSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return LayerLegendSwatches.ForAssetType(source.AssetType, source.Layers);
    }

    /// <summary>The asset type's effective style under the draft.</summary>
    public static LayerLegendSwatch TypeSwatch(LayerStyleSource source, LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return LayerLegendSwatches.Overlay(TypeBase(source), LayerStyleOverrides.Normalize(draft.LayerStyle), draft.MarkerSymbols);
    }

    /// <summary>What a rule's fields inherit: its layer's style with the asset type's override over it.</summary>
    public static LayerLegendSwatch RuleBase(LayerStyleSource source, LayerStyleDraft draft, LayerStyleRuleDraft rule)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(rule);
        var typeSwatch = TypeSwatch(source, draft);
        var swatch = LayerLegendSwatches.Overlay(
            LayerLegendSwatches.ForRule(rule.Rule, source.Layers, typeSwatch, source.AssetType), LayerStyleOverrides.Normalize(draft.LayerStyle), draft.MarkerSymbols);
        return swatch.Geometry is null ? swatch with { Geometry = typeSwatch.Geometry } : swatch;
    }

    /// <summary>A rule's effective style under the draft.</summary>
    public static LayerLegendSwatch RuleSwatch(LayerStyleSource source, LayerStyleDraft draft, LayerStyleRuleDraft rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return LayerLegendSwatches.Overlay(RuleBase(source, draft, rule), LayerStyleOverrides.Normalize(rule.Style), draft.MarkerSymbols);
    }

    /// <summary>Each class's swatch of the draft's classification (none without one).</summary>
    public static IReadOnlyList<LayerLegendSwatch> ClassSwatches(LayerStyleSource source, LayerStyleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Classification is not { } scheme) return [];
        var typeSwatch = TypeSwatch(source, draft);
        return [.. scheme.Classes.Select((_, i) => LayerLegendSwatches.ForClass(typeSwatch, scheme, i))];
    }

    /// <summary>The geometry the drawer offers controls for: the asset type's allowed one, else its style's; <c>null</c> = any.</summary>
    public static GeometryType? GeometryOf(LayerStyleSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.AssetType.AllowedGeometryType
            ?? (source.AssetType.DefaultLayerId is { } id ? source.Layers.FirstOrDefault(l => l.Id == id)?.GeometryType : null);
    }
}
