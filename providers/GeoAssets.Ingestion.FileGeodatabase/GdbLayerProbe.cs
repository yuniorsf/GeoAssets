using GeoAssets.Ingestion.Sources;
using OSGeo.OGR;
using OSGeo.OSR;
using NtsEnvelope = NetTopologySuite.Geometries.Envelope;
using OgrEnvelope = OSGeo.OGR.Envelope;
using OgrGeometry = OSGeo.OGR.Geometry;
using OgrLayer = OSGeo.OGR.Layer;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: measures a File Geodatabase layer for the inventory (<see cref="GdbLayerFacts"/>): count, geometry type,
/// extent, and the first coordinate of each of the first <see cref="GeometrySanity.SampleSize"/> shapes in the working
/// CRS (for <see cref="GeometrySanity.FindSpreadDefect"/>). Leaves the layer's reading reset.
/// </summary>
internal static class GdbLayerProbe
{
    public static GdbLayerFacts Inspect(OgrLayer layer, CoordinateTransformation toWorking, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(toWorking);
        var recordCount = Math.Max(0, layer.GetFeatureCount(1));
        var geometryType = Ogr.GeometryTypeToName(layer.GetGeomType());
        var extent = Extent(layer);

        var sampled = 0;
        var distinctX = new HashSet<double>();
        var point = new double[3];
        layer.ResetReading();
        try
        {
            Feature? next;
            while (sampled < GeometrySanity.SampleSize && (next = layer.GetNextFeature()) is not null)
            {
                using var feature = next;
                ct.ThrowIfCancellationRequested();
                using var geometry = feature.GetGeometryRef();
                if (geometry is null || !TryFirstCoordinate(geometry, out point[0], out point[1]))
                    continue;

                point[2] = 0;
                if (!TryTransform(toWorking, point))
                    continue;

                sampled++;
                distinctX.Add(Math.Round(point[0]));
            }
        }
        finally
        {
            layer.ResetReading();
        }

        return new GdbLayerFacts(recordCount, geometryType, extent, sampled, distinctX.Count);
    }

    /// <summary>
    /// XD01-627: how many of the layer's features do not intersect <paramref name="area"/> (lon/lat, see
    /// <see cref="OgrTransformations.GeographicExtent"/>) — the layer's count less its count under the area as a spatial
    /// filter; <c>null</c> when the area cannot be placed in the layer's CRS. Leaves the layer unfiltered and its reading reset.
    /// </summary>
    public static long? CountOutside(OgrLayer layer, NtsEnvelope area)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(area);
        using var reference = layer.GetSpatialRef();
        if (reference is null)
            return null;

        using var filter = OgrTransformations.AreaIn(reference, area);
        if (filter is null)
            return null;

        var total = Math.Max(0, layer.GetFeatureCount(1));
        try
        {
            layer.SetSpatialFilter(filter);
            return Math.Max(0, total - Math.Max(0, layer.GetFeatureCount(1)));
        }
        finally
        {
            layer.SetSpatialFilter(null);
            layer.ResetReading();
        }
    }

    /// <summary>The layer's extent in its own CRS (x = easting/longitude), else <c>null</c> when it has none.</summary>
    public static NtsEnvelope? Extent(OgrLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        using var extent = new OgrEnvelope();
        try
        {
            if (layer.GetExtent(extent, 1) != 0)
                return null;
        }
        catch (ApplicationException)
        {
            return null;
        }

        var envelope = new NtsEnvelope(extent.MinX, extent.MaxX, extent.MinY, extent.MaxY);
        return double.IsFinite(extent.MinX) && double.IsFinite(extent.MaxX) && double.IsFinite(extent.MinY) && double.IsFinite(extent.MaxY)
            ? envelope
            : null;
    }

    private static bool TryFirstCoordinate(OgrGeometry geometry, out double x, out double y)
    {
        x = double.NaN;
        y = double.NaN;
        if (geometry.IsEmpty())
            return false;

        var part = geometry;
        while (part.GetGeometryCount() > 0)
            part = part.GetGeometryRef(0);
        if (part.GetPointCount() == 0)
            return false;

        x = part.GetX(0);
        y = part.GetY(0);
        return double.IsFinite(x) && double.IsFinite(y);
    }

    private static bool TryTransform(CoordinateTransformation transformation, double[] point)
    {
        try
        {
            transformation.TransformPoint(point);
        }
        catch (ApplicationException)
        {
            return false;
        }

        return double.IsFinite(point[0]) && double.IsFinite(point[1]);
    }
}
