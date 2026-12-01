using System.Globalization;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// Resolves a feature's <see cref="LayerStyleOptions"/> under an open Project's layer scope (XD01-503) — what the
/// Leaflet modes draw and MapLibre's GeoJSON overlay is styled from. Without a scope (<c>null</c>
/// <see cref="TenantLayerScope"/>) it is <see cref="LayerResolver.Resolve"/>'s layer, as before. With one:
/// <list type="number">
///   <item>the rules are evaluated at their <see cref="ProjectRuleOverride.PriorityOverride"/> — the layer and the rule a
///   feature resolves to both follow it;</item>
///   <item>the style is the resolved layer's (else the asset type's default — its color, 3 px, radius 8, 35 % fill, as
///   <c>geoassets.js</c> draws an unstyled feature), then the asset type's <see cref="ProjectLayerOverride.Style"/>, then
///   its matched rule's <see cref="ProjectRuleOverride.StyleOverride"/>, then its classification class's color (and, for a
///   scheme with <see cref="ProjectClassificationScheme.MinSize"/> and <see cref="ProjectClassificationScheme.MaxSize"/>,
///   a radius graduated over the classes in legend order);</item>
///   <item>it is <see cref="LayerStyleOptions.Hidden"/> when its asset type, matched rule or class is not visible, and not
///   <see cref="LayerStyleOptions.Interactive"/> when one of them is not selectable.</item>
/// </list>
/// A class is matched on the feature's custom attribute <see cref="ProjectClassificationScheme.FieldName"/>: by its
/// invariant text (<see cref="ProjectClassificationMethod.UniqueValues"/>) or as a number in
/// [<see cref="ProjectClassificationClass.Min"/>, <see cref="ProjectClassificationClass.Max"/>) — the last class's upper
/// bound inclusive.
/// The marker (XD01-509) resolves the same way, member by member: the layer's <see cref="Layer.MarkerShape"/> and
/// <see cref="Layer.IconUrl"/> (and, XD01-510, <see cref="Layer.IconTint"/>), else the asset type's (<see cref="MarkerShapes"/>),
/// then the overrides'. An asset type with a
/// marker of its own is styled even when no layer resolves and no scope applies, so its points are drawn as that marker.
/// A Project shape (XD01-511, <see cref="MarkerShape.Custom"/>) set by an override comes with its outline, version and anchor
/// from the scope's <see cref="TenantLayerScope.MarkerSymbols"/> (<see cref="LayerStyleOptions.MarkerOutline"/>); one the
/// library lacks is a circle.
/// </summary>
public static class ProjectLayerScopeStyles
{
    private const double DefaultWeight = 3;
    private const double DefaultRadius = 8;
    private const double DefaultFillOpacity = 0.35;

    /// <summary>The style of <paramref name="feature"/> of <paramref name="assetType"/>; <c>null</c> when neither a layer
    /// nor the scope styles it (the JS default then applies).</summary>
    public static LayerStyleOptions? Resolve(
        GeoFeature feature,
        AssetType assetType,
        IReadOnlyList<Layer> layers,
        IReadOnlyList<LayerRule> rules,
        TenantLayerScope? scope)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(assetType);
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(rules);

        if (scope is null)
        {
            if (LayerResolver.Resolve(feature, assetType, layers, rules) is { } plain) return ToJsStyle(plain, assetType);
            return HasOwnMarker(assetType) ? DefaultStyle(assetType) : null;
        }

        var effectiveRules = scope.WithPriorities(rules);
        var layer = LayerResolver.Resolve(feature, assetType, layers, effectiveRules);
        var rule = LayerResolver.MatchingRule(feature, assetType, effectiveRules);

        scope.Layers.TryGetValue(assetType.Id, out var typeOverride);
        var ruleOverride = rule is not null && scope.Rules.TryGetValue(rule.Id, out var o) ? o : null;
        scope.Classifications.TryGetValue(assetType.Id, out var scheme);
        var classIndex = scheme is null ? -1 : ClassIndexOf(scheme, feature);

        if (layer is null && typeOverride is null && ruleOverride is null && classIndex < 0)
            return HasOwnMarker(assetType) ? DefaultStyle(assetType) : null;

        var style = layer is null ? DefaultStyle(assetType) : ToJsStyle(layer, assetType);
        style = Overlay(style, typeOverride?.Style, feature, scope);
        style = Overlay(style, ruleOverride?.StyleOverride, feature, scope);

        var cls = classIndex >= 0 ? scheme!.Classes[classIndex] : null;
        if (cls is not null) style = Classified(style, scheme!, classIndex);

        return style with
        {
            Hidden = typeOverride is { Visible: false } || ruleOverride is { Visible: false } || cls is { Visible: false },
            Interactive = typeOverride is not { Selectable: false } && ruleOverride is not { Selectable: false } && cls is not { Selectable: false },
        };
    }

    /// <summary>A <see cref="Layer"/> as the JS render path takes it.</summary>
    public static LayerStyleOptions ToJsStyle(Layer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return new LayerStyleOptions(
            Color: layer.Color,
            Weight: layer.Weight,
            Radius: layer.Radius,
            FillColor: layer.FillColor,
            FillOpacity: layer.FillOpacity,
            DashArray: string.IsNullOrEmpty(layer.DashArray) ? null : layer.DashArray,
            IconUrl: string.IsNullOrEmpty(layer.IconUrl) ? null : layer.IconUrl,
            MarkerShape: MarkerShapes.Catalog(layer.MarkerShape),
            IconTint: layer.IconTint == true);
    }

    /// <summary>
    /// <see cref="ToJsStyle(Layer)"/> for a feature of <paramref name="assetType"/>: a layer without a marker shape or icon
    /// (or icon tint, XD01-510) takes the type's (<see cref="MarkerShapes"/>, XD01-509).
    /// </summary>
    public static LayerStyleOptions ToJsStyle(Layer layer, AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return ToJsStyle(layer) with
        {
            IconUrl = MarkerShapes.IconOf(layer, assetType),
            MarkerShape = MarkerShapes.Of(layer, assetType),
            IconTint = MarkerShapes.TintOf(layer, assetType) == true,
        };
    }

    /// <summary>Whether <paramref name="assetType"/> sets a marker of its own (a shape or an icon) — what styles its points
    /// when no layer does (XD01-509).</summary>
    public static bool HasOwnMarker(AssetType assetType)
    {
        ArgumentNullException.ThrowIfNull(assetType);
        return MarkerShapes.Effective(MarkerShapes.Catalog(assetType.MarkerShape), assetType.IconUrl) != MarkerShape.Circle;
    }

    /// <summary>
    /// The index in <paramref name="scheme"/>'s classes of the class <paramref name="feature"/> falls in, or -1 (no value,
    /// a non-numeric value for a range scheme, or outside every class).
    /// </summary>
    public static int ClassIndexOf(ProjectClassificationScheme scheme, GeoFeature feature)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        ArgumentNullException.ThrowIfNull(feature);
        if (!feature.Properties.CustomAttributes.TryGetValue(scheme.FieldName, out var text)) return -1;

        var classes = scheme.Classes;
        if (scheme.Method == ProjectClassificationMethod.UniqueValues)
            return classes.FindIndex(c => c.Value is not null && string.Equals(c.Value, text, StringComparison.Ordinal));

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value))
            return -1;

        for (var i = 0; i < classes.Count; i++)
        {
            var c = classes[i];
            if (c.Min is not { } min || c.Max is not { } max) continue;
            var last = i == classes.Count - 1;
            if (value >= min && (last ? value <= max : value < max)) return i;
        }

        return -1;
    }

    /// <summary>The graduated radius of the class <paramref name="index"/>, or <c>null</c> when the scheme has no size range.</summary>
    public static double? GraduatedSize(ProjectClassificationScheme scheme, int index)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        if (scheme.MinSize is not { } min || scheme.MaxSize is not { } max) return null;
        var n = scheme.Classes.Count;
        return n <= 1 ? min : min + ((max - min) * index / (n - 1));
    }

    private static LayerStyleOptions DefaultStyle(AssetType assetType) =>
        new(assetType.Color, DefaultWeight, DefaultRadius, assetType.Color, DefaultFillOpacity, DashArray: null,
            IconUrl: MarkerShapes.IconOf(null, assetType), MarkerShape: MarkerShapes.Catalog(assetType.MarkerShape), IconTint: assetType.IconTint == true);

    private static LayerStyleOptions Classified(LayerStyleOptions style, ProjectClassificationScheme scheme, int index)
    {
        var cls = scheme.Classes[index];
        var color = string.IsNullOrWhiteSpace(cls.Color) ? null : cls.Color;
        return style with
        {
            Color = color ?? style.Color,
            FillColor = color ?? style.FillColor,
            Radius = GraduatedSize(scheme, index) ?? style.Radius,
        };
    }

    private static LayerStyleOptions Overlay(LayerStyleOptions style, ProjectStyleOverride? o, GeoFeature feature, TenantLayerScope scope)
    {
        if (o is null) return style;
        if (o.MarkerShape is { } shape) style = WithShape(style, shape, o.MarkerSymbolId, scope);
        return style with
        {
            Color = NonBlank(o.Color) ?? style.Color,
            FillColor = NonBlank(o.FillColor) ?? style.FillColor,
            FillOpacity = o.FillOpacity ?? style.FillOpacity,
            Weight = o.Weight ?? style.Weight,
            Radius = o.Radius ?? style.Radius,
            DashArray = o.DashArray is null ? style.DashArray : NonBlank(o.DashArray),
            IconUrl = NonBlank(o.IconUrl) ?? style.IconUrl,
            IconTint = o.IconTint ?? style.IconTint,
            OffsetX = o.OffsetX ?? style.OffsetX,
            OffsetY = o.OffsetY ?? style.OffsetY,
            Rotation = RotationOf(o, feature) ?? style.Rotation,
        };
    }

    /// <summary><paramref name="style"/> drawn as <paramref name="shape"/>: a Project shape (XD01-511) with its outline,
    /// version and anchor — a circle when the library lacks it; any other shape without them.</summary>
    private static LayerStyleOptions WithShape(LayerStyleOptions style, MarkerShape shape, Guid? symbolId, TenantLayerScope scope)
    {
        if (shape != MarkerShape.Custom)
            return style with { MarkerShape = shape, MarkerOutline = null, MarkerSymbolVersion = null, MarkerAnchor = null };

        return ProjectMarkerSymbols.Find(scope.MarkerSymbols, symbolId) is { } symbol
            ? style with
            {
                MarkerShape = MarkerShape.Custom,
                MarkerOutline = symbol.Outline,
                MarkerSymbolVersion = SvgPathOutline.VersionOf(symbol.Outline),
                MarkerAnchor = symbol.Anchor == MarkerSymbolAnchor.Bottom ? "bottom" : null,
            }
            : style with { MarkerShape = MarkerShape.Circle, MarkerOutline = null, MarkerSymbolVersion = null, MarkerAnchor = null };
    }

    /// <summary>The rotation <paramref name="o"/> gives <paramref name="feature"/>: its <see cref="ProjectStyleOverride.RotationField"/>
    /// attribute when it holds a number, else <see cref="ProjectStyleOverride.RotationAngle"/>.</summary>
    private static double? RotationOf(ProjectStyleOverride o, GeoFeature feature)
    {
        if (!string.IsNullOrWhiteSpace(o.RotationField)
            && feature.Properties.CustomAttributes.TryGetValue(o.RotationField, out var text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees)
            && double.IsFinite(degrees))
        {
            return degrees;
        }

        return o.RotationAngle;
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
