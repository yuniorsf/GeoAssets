using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// The effective styles the legend previews (XD01-504), resolved the way the map resolves a feature's under a Project scope
/// (XD01-503): the layer's style (else the asset type's default — its color, 3 px, radius 8, 35 % fill), then the asset type's
/// <see cref="ProjectLayerOverride.Style"/>, then the rule's <see cref="ProjectRuleOverride.StyleOverride"/>, then a class's
/// color (and graduated radius).
/// </summary>
public static class LayerLegendSwatches
{
    private const double DefaultWeight = 3;
    private const double DefaultRadius = 8;
    private const double DefaultFillOpacity = 0.35;

    /// <summary>The swatch of <paramref name="layer"/>.</summary>
    public static LayerLegendSwatch FromLayer(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return new LayerLegendSwatch(
            layer.GeometryType,
            layer.Color,
            layer.FillColor,
            layer.FillOpacity,
            layer.Weight,
            layer.Radius,
            NonBlank(layer.DashArray),
            NonBlank(layer.IconUrl),
            MarkerShape: MarkerShapes.Catalog(layer.MarkerShape),
            IconTint: layer.IconTint);
    }

    /// <summary>The swatch of an asset type no layer styles: its color, 3 px, radius 8, 35 % fill.</summary>
    public static LayerLegendSwatch Default(AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return new LayerLegendSwatch(
            assetType.AllowedGeometryType,
            assetType.Color,
            assetType.Color,
            DefaultFillOpacity,
            DefaultWeight,
            DefaultRadius,
            DashArray: null,
            IconUrl: NonBlank(assetType.IconUrl),
            MarkerShape: MarkerShapes.Catalog(assetType.MarkerShape),
            IconTint: assetType.IconTint);
    }

    /// <summary>The base swatch of <paramref name="assetType"/>: its default layer's, else <see cref="Default"/>.</summary>
    public static LayerLegendSwatch ForAssetType(AssetType assetType, IReadOnlyList<Layer> layers)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        ArgumentNullException.ThrowIfNull(layers);
        var layer = assetType.DefaultLayerId is { } id ? layers.FirstOrDefault(l => l.Id == id) : null;
        return layer is null ? Default(assetType) : WithGeometry(WithTypeMarker(FromLayer(layer), assetType), assetType);
    }

    /// <summary>
    /// The base swatch of <paramref name="rule"/>: its layer's, else <paramref name="assetTypeSwatch"/>. With
    /// <paramref name="assetType"/>, a layer without a marker shape or icon takes the type's (XD01-509, as the map does).
    /// </summary>
    public static LayerLegendSwatch ForRule(LayerRule rule, IReadOnlyList<Layer> layers, LayerLegendSwatch assetTypeSwatch, AssetType? assetType = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(assetTypeSwatch);
        var layer = layers.FirstOrDefault(l => l.Id == rule.LayerId);
        if (layer is null) return assetTypeSwatch;
        return assetType is null ? FromLayer(layer) : WithTypeMarker(FromLayer(layer), assetType);
    }

    /// <summary><paramref name="swatch"/> (a layer's) with <paramref name="assetType"/>'s marker shape, icon and icon tint
    /// where it has none (XD01-509, XD01-510).</summary>
    private static LayerLegendSwatch WithTypeMarker(LayerLegendSwatch swatch, AssetType assetType) => swatch with
    {
        MarkerShape = swatch.MarkerShape ?? MarkerShapes.Catalog(assetType.MarkerShape),
        IconUrl = swatch.IconUrl ?? NonBlank(assetType.IconUrl),
        IconTint = swatch.IconTint ?? assetType.IconTint,
    };

    /// <summary><paramref name="swatch"/> with <paramref name="style"/>'s non-null members laid over it.</summary>
    public static LayerLegendSwatch Overlay(LayerLegendSwatch swatch, ProjectStyleOverride? style) => Overlay(swatch, style, symbols: null);

    /// <summary>
    /// <paramref name="swatch"/> with <paramref name="style"/>'s non-null members laid over it — a Project shape (XD01-511)
    /// with its outline from <paramref name="symbols"/> (the scope's library; none found = a circle).
    /// </summary>
    public static LayerLegendSwatch Overlay(LayerLegendSwatch swatch, ProjectStyleOverride? style, IReadOnlyList<ProjectMarkerSymbol>? symbols)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        if (style is null) return swatch;
        if (style.MarkerShape is { } shape)
        {
            swatch = swatch with
            {
                MarkerShape = shape,
                MarkerOutline = shape == MarkerShape.Custom ? ProjectMarkerSymbols.Find(symbols, style.MarkerSymbolId)?.Outline : null,
                MarkerSymbolId = shape == MarkerShape.Custom ? style.MarkerSymbolId : null,
            };
        }

        return swatch with
        {
            Color = NonBlank(style.Color) ?? swatch.Color,
            FillColor = NonBlank(style.FillColor) ?? swatch.FillColor,
            FillOpacity = style.FillOpacity ?? swatch.FillOpacity,
            Weight = style.Weight ?? swatch.Weight,
            Radius = style.Radius ?? swatch.Radius,
            DashArray = style.DashArray is null ? swatch.DashArray : NonBlank(style.DashArray),
            IconUrl = NonBlank(style.IconUrl) ?? swatch.IconUrl,
            IconTint = style.IconTint ?? swatch.IconTint,
            OffsetX = style.OffsetX ?? swatch.OffsetX,
            OffsetY = style.OffsetY ?? swatch.OffsetY,
            LineOffset = style.LineOffset ?? swatch.LineOffset,
            RotationAngle = style.RotationAngle ?? swatch.RotationAngle,
            RotationField = NonBlank(style.RotationField) ?? swatch.RotationField,
        };
    }

    /// <summary>
    /// <paramref name="swatch"/> as the class <paramref name="index"/> of <paramref name="scheme"/> draws it: the class's color
    /// for stroke and fill and, for a scheme with a size range, a radius graduated over the classes in legend order.
    /// </summary>
    public static LayerLegendSwatch ForClass(LayerLegendSwatch swatch, ProjectClassificationScheme scheme, int index)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        ArgumentNullException.ThrowIfNull(scheme);
        var color = NonBlank(scheme.Classes[index].Color);
        return swatch with
        {
            Color = color ?? swatch.Color,
            FillColor = color ?? swatch.FillColor,
            Radius = GraduatedSize(scheme, index) ?? swatch.Radius,
        };
    }

    /// <summary>The graduated radius of the class <paramref name="index"/>, or <c>null</c> when the scheme has no size range.</summary>
    public static double? GraduatedSize(ProjectClassificationScheme scheme, int index)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        if (scheme.MinSize is not { } min || scheme.MaxSize is not { } max) return null;
        var count = scheme.Classes.Count;
        return count <= 1 ? min : min + ((max - min) * index / (count - 1));
    }

    /// <summary>Whether <paramref name="style"/> changes anything (any member set).</summary>
    public static bool Changes(ProjectStyleOverride? style) =>
        style is not null
        && (style.Color is not null || style.FillColor is not null || style.FillOpacity is not null
            || style.Weight is not null || style.Radius is not null || style.DashArray is not null
            || style.IconUrl is not null || style.OffsetX is not null || style.OffsetY is not null
            || style.LineOffset is not null || style.RotationAngle is not null || style.RotationField is not null
            || style.MarkerShape is not null || style.IconTint is not null);

    private static LayerLegendSwatch WithGeometry(LayerLegendSwatch swatch, AssetType assetType) =>
        assetType.AllowedGeometryType is { } geometry ? swatch with { Geometry = geometry } : swatch;

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
