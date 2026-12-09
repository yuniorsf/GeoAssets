using System.Globalization;
using NetTopologySuite.Geometries;

namespace GeoAssets.Ingestion.Sources;

/// <summary>
/// XD01-455: the format-independent geometry sanity checks of an inventory. A sample of at least
/// <see cref="MinShapesForSpreadCheck"/> shapes (of the first <see cref="SampleSize"/>) is corrupt when they collapse
/// onto fewer than <see cref="MinDistinctXShare"/> distinct metre-rounded X positions; a layer extent is corrupt when it
/// is not inside the expected area (both in the same CRS, the caller's margin already applied) — unless, XD01-627, at most
/// <see cref="MaxOutsideAreaShare"/> of its features lie outside it (<see cref="IsToleratedOutsideArea"/>).
/// </summary>
public static class GeometrySanity
{
    public const int SampleSize = 10_000;
    public const int MinShapesForSpreadCheck = 1_000;
    public const double MinDistinctXShare = 0.01;

    /// <summary>
    /// XD01-627: the largest share of a layer's features that may lie outside the expected area without making the layer
    /// corrupt. A wrong CRS, swapped axes or junk coordinates move most of a layer; a few real features just past the
    /// area's edge (COELBA's 39 HV towers west of its concession) do not.
    /// </summary>
    public const double MaxOutsideAreaShare = 0.01;

    /// <summary>A description of the defect when <paramref name="sampled"/> shapes hold too few distinct X positions, else <c>null</c>.</summary>
    public static string? FindSpreadDefect(int sampled, int distinctMetreX) =>
        sampled >= MinShapesForSpreadCheck && distinctMetreX < sampled * MinDistinctXShare
            ? string.Create(CultureInfo.InvariantCulture, $"the first {sampled} shapes collapse onto {distinctMetreX} distinct X positions")
            : null;

    /// <summary>
    /// XD01-627: whether <paramref name="outside"/> features of a layer of <paramref name="total"/> outside the expected
    /// area are few enough (at most <see cref="MaxOutsideAreaShare"/> of them) for the layer to stay usable.
    /// </summary>
    public static bool IsToleratedOutsideArea(long outside, long total) =>
        total > 0 && outside >= 0 && outside <= total * MaxOutsideAreaShare;

    /// <summary>A description of the defect when <paramref name="layerExtent"/> is not inside <paramref name="area"/>, else <c>null</c> (also for an empty extent).</summary>
    public static string? FindAreaDefect(Envelope layerExtent, Envelope area)
    {
        ArgumentNullException.ThrowIfNull(layerExtent);
        ArgumentNullException.ThrowIfNull(area);
        if (layerExtent.IsNull || (!area.IsNull && area.Contains(layerExtent)))
        {
            return null;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"the extent ({layerExtent.MinX:R}, {layerExtent.MinY:R}) - ({layerExtent.MaxX:R}, {layerExtent.MaxY:R}) lies outside the expected area ({area.MinX:R}, {area.MinY:R}) - ({area.MaxX:R}, {area.MaxY:R})");
    }
}
