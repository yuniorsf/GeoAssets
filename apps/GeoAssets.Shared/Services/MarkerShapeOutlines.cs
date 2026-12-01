using System.Globalization;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The outlines of the built-in point marker shapes (XD01-509) around (0, 0) within the unit circle, y down — the same as
/// <c>geoassets.maplibre.js</c>'s <c>MARKER_SHAPE_POLYGONS</c> (its SDF images) and <c>geoassets.js</c>'s SVG markers — for
/// the legend's and the style drawer's SVG previews.
/// </summary>
public static class MarkerShapeOutlines
{
    private static readonly Dictionary<MarkerShape, (double X, double Y)[]> Outlines = new Dictionary<MarkerShape, (double X, double Y)[]>
    {
        [MarkerShape.Square] = [(-0.8, -0.8), (0.8, -0.8), (0.8, 0.8), (-0.8, 0.8)],
        [MarkerShape.Triangle] = [(0, -1), (1, 0.75), (-1, 0.75)],
        [MarkerShape.Diamond] = [(0, -1), (1, 0), (0, 1), (-1, 0)],
        [MarkerShape.Star] = Star(),
        [MarkerShape.Cross] = [(-0.3, -1), (0.3, -1), (0.3, -0.3), (1, -0.3), (1, 0.3), (0.3, 0.3), (0.3, 1), (-0.3, 1), (-0.3, 0.3), (-1, 0.3), (-1, -0.3), (-0.3, -0.3)],
    };

    /// <summary>Whether <paramref name="shape"/> is drawn from an outline (not a circle, not an icon).</summary>
    public static bool HasOutline(MarkerShape shape) => Outlines.ContainsKey(shape);

    /// <summary>
    /// The SVG <c>points</c> of <paramref name="shape"/>'s outline scaled by <paramref name="radius"/> around
    /// (<paramref name="cx"/>, <paramref name="cy"/>), invariant culture; <c>null</c> for a shape without one.
    /// </summary>
    public static string? Points(MarkerShape shape, double cx, double cy, double radius) =>
        Outlines.TryGetValue(shape, out var outline)
            ? string.Join(' ', outline.Select(p => $"{Number(cx + (p.X * radius))},{Number(cy + (p.Y * radius))}"))
            : null;

    /// <summary>The SVG path data of a built-in shape's unit outline (XD01-511, the shape editor's templates); <c>null</c> for
    /// a shape without one.</summary>
    public static string? Path(MarkerShape shape) =>
        Outlines.TryGetValue(shape, out var outline)
            ? "M " + string.Join(" L ", outline.Select(p => $"{Number(p.X)} {Number(p.Y)}")) + " Z"
            : null;

    /// <summary>
    /// The SVG path data of a Project shape's normalized <paramref name="outline"/> (XD01-511) scaled by
    /// <paramref name="radius"/> around (<paramref name="cx"/>, <paramref name="cy"/>) — drawn with <c>fill-rule="evenodd"</c>;
    /// <c>null</c> for no readable outline.
    /// </summary>
    public static string? CustomPath(string? outline, double cx, double cy, double radius) =>
        SvgPathOutline.Scaled(outline, cx, cy, radius);

    private static (double X, double Y)[] Star()
    {
        var points = new (double X, double Y)[10];
        for (var i = 0; i < points.Length; i++)
        {
            var r = i % 2 == 0 ? 1 : 0.45;
            var a = (-Math.PI / 2) + (i * Math.PI / 5);
            points[i] = (Math.Round(r * Math.Cos(a), 4), Math.Round(r * Math.Sin(a), 4));
        }

        return points;
    }

    private static string Number(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);
}
