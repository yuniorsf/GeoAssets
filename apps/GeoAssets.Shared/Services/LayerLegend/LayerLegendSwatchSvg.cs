using System.Globalization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// The attribute values of a legend swatch's SVG preview (XD01-504) in a 24×24 view box — sizes scaled and clamped so any
/// style stays readable at legend size, numbers in invariant culture.
/// </summary>
public static class LayerLegendSwatchSvg
{
    /// <summary>The view box's center.</summary>
    public const double Center = 12;

    /// <summary>How far an offset may move the symbol from <see cref="Center"/>.</summary>
    public const double MaxOffset = 4;

    /// <summary>Which shape previews <paramref name="swatch"/>: a point, a line, else an area.</summary>
    public static GeometryType Shape(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return swatch.Geometry is GeometryType.Point or GeometryType.LineString ? swatch.Geometry.Value : GeometryType.Polygon;
    }

    /// <summary>The point marker's radius: three quarters of the style's, between 3 and 8.</summary>
    public static string PointRadius(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return Number(Math.Clamp(swatch.Radius * 0.75, 3, 8));
    }

    /// <summary>
    /// The shape a point swatch draws (XD01-509): the swatch's <see cref="LayerLegendSwatch.Marker"/> — an icon only when
    /// <paramref name="iconAllowed"/> says its URL may be requested (as the map does), else a circle.
    /// </summary>
    public static MarkerShape PointMarker(LayerLegendSwatch swatch, Func<string?, bool> iconAllowed)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        ArgumentNullException.ThrowIfNull(iconAllowed);
        var marker = swatch.Marker;
        return marker == MarkerShape.Icon && !iconAllowed(swatch.IconUrl) ? MarkerShape.Circle : marker;
    }

    /// <summary>The SVG <c>points</c> of a built-in shape's outline at the swatch's size (radius between 4 and 9, so a
    /// shape reads as large as the circle it replaces); <c>null</c> for a circle or an icon.</summary>
    public static string? ShapePoints(LayerLegendSwatch swatch, MarkerShape shape)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return MarkerShapeOutlines.Points(shape, Center, Center, Math.Clamp(swatch.Radius * 0.9, 4, 9));
    }

    /// <summary>The SVG path data of a Project shape's outline (XD01-511, <see cref="LayerLegendSwatch.MarkerOutline"/>) at the
    /// size <see cref="ShapePoints"/> draws a built-in shape; <c>null</c> without one.</summary>
    public static string? CustomPath(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return MarkerShapeOutlines.CustomPath(swatch.MarkerOutline, Center, Center, Math.Clamp(swatch.Radius * 0.9, 4, 9));
    }

    /// <summary>The stroke width: the style's weight between 1 and 5.</summary>
    public static string StrokeWidth(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return Number(Math.Clamp(swatch.Weight, 1, 5));
    }

    /// <summary>The fill opacity, between 0 and 1.</summary>
    public static string FillOpacity(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return Number(Math.Clamp(swatch.FillOpacity, 0, 1));
    }

    /// <summary>The dash pattern, or <c>null</c> for a solid stroke.</summary>
    public static string? DashArray(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        return string.IsNullOrWhiteSpace(swatch.DashArray) ? null : swatch.DashArray;
    }

    /// <summary>
    /// The symbol's SVG <c>transform</c>: its offset (a line's perpendicular offset moves it down) clamped to
    /// <see cref="MaxOffset"/>, then a point's or area's fixed rotation about the center; <c>null</c> when neither applies.
    /// </summary>
    public static string? Transform(LayerLegendSwatch swatch)
    {
        ArgumentNullException.ThrowIfNull(swatch);
        var shape = Shape(swatch);
        var dx = shape == GeometryType.LineString ? 0 : Clamp(swatch.OffsetX);
        var dy = shape == GeometryType.LineString ? Clamp(swatch.LineOffset) : Clamp(swatch.OffsetY);
        var angle = shape == GeometryType.LineString ? 0 : swatch.RotationAngle ?? 0;

        var parts = new List<string>(2);
        if (dx != 0 || dy != 0) parts.Add($"translate({Number(dx)} {Number(dy)})");
        if (angle != 0) parts.Add($"rotate({Number(angle)} {Number(Center)} {Number(Center)})");
        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    /// <summary><paramref name="value"/> as an SVG number (invariant culture, at most two decimals).</summary>
    public static string Number(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    private static double Clamp(double? value) => value is { } v && double.IsFinite(v) ? Math.Clamp(v, -MaxOffset, MaxOffset) : 0;
}
