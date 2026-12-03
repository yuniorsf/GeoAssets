using GeoAssets.Provider.Gdal;
using OSGeo.OSR;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: the metric working CRS of a delivery — SIRGAS 2000 / UTM, in the zone of a representative lon/lat point:
/// EPSG <c>31960 + zone</c> south of the equator (zones 17S–25S), <c>31954 + zone</c> on or north of it (11N–22N).
/// </summary>
internal static class WorkingProjection
{
    private const int SouthBase = 31960;
    private const int NorthBase = 31954;

    /// <exception cref="ArgumentOutOfRangeException">The point is not a lon/lat, or its zone has no SIRGAS 2000 / UTM code.</exception>
    public static int EpsgFor(double lon, double lat)
    {
        if (!double.IsFinite(lon) || !double.IsFinite(lat) || lon is < -180 or > 180 || lat is < -90 or > 90)
            throw new ArgumentOutOfRangeException(nameof(lon), FormattableString.Invariant($"({lon}, {lat}) is not a longitude/latitude."));

        var zone = Math.Min(60, (int)Math.Floor((lon + 180) / 6) + 1);
        if (lat < 0)
        {
            return zone is >= 17 and <= 25
                ? SouthBase + zone
                : throw new ArgumentOutOfRangeException(nameof(lon), FormattableString.Invariant($"UTM zone {zone}S has no SIRGAS 2000 projection (17S-25S)."));
        }

        return zone is >= 11 and <= 22
            ? NorthBase + zone
            : throw new ArgumentOutOfRangeException(nameof(lon), FormattableString.Invariant($"UTM zone {zone}N has no SIRGAS 2000 projection (11N-22N)."));
    }

    /// <summary>The WKT of EPSG <paramref name="epsg"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">GDAL/PROJ doesn't know the code.</exception>
    public static string WktFor(int epsg)
    {
        GdalNativeInitializer.EnsureInitialized();
        using var reference = new SpatialReference(null);
        try
        {
            if (reference.ImportFromEPSG(epsg) != 0)
                throw new ArgumentOutOfRangeException(nameof(epsg), epsg, "Unknown EPSG code.");
            _ = reference.ExportToWkt(out var wkt, null);
            return wkt;
        }
        catch (ApplicationException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(epsg), epsg, $"Unknown EPSG code: {exception.Message}");
        }
    }
}
