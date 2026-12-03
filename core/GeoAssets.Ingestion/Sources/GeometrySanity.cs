using System.Globalization;
using NetTopologySuite.Geometries;

namespace GeoAssets.Ingestion.Sources;

/// <summary>
/// XD01-455: the format-independent geometry sanity checks of an inventory. A sample of at least
/// <see cref="MinShapesForSpreadCheck"/> shapes (of the first <see cref="SampleSize"/>) is corrupt when they collapse
/// onto fewer than <see cref="MinDistinctXShare"/> distinct metre-rounded X positions; a layer extent is corrupt when it
/// is not inside the expected area (both in the same CRS, the caller's margin already applied).
/// </summary>
public static class GeometrySanity
{
    public const int SampleSize = 10_000;
    public const int MinShapesForSpreadCheck = 1_000;
    public const double MinDistinctXShare = 0.01;

    /// <summary>A description of the defect when <paramref name="sampled"/> shapes hold too few distinct X positions, else <c>null</c>.</summary>
    public static string? FindSpreadDefect(int sampled, int distinctMetreX) =>
        sampled >= MinShapesForSpreadCheck && distinctMetreX < sampled * MinDistinctXShare
            ? string.Create(CultureInfo.InvariantCulture, $"the first {sampled} shapes collapse onto {distinctMetreX} distinct X positions")
            : null;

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
