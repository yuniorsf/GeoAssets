using OSGeo.OSR;
using NtsEnvelope = NetTopologySuite.Geometries.Envelope;
using OgrLayer = OSGeo.OGR.Layer;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: the OSR pieces the adapter shares — a layer's CRS as WKT, the transformation from it to a working CRS and
/// its extent in SIRGAS 2000 lon/lat — all in traditional GIS axis order (x = easting/longitude).
/// </summary>
internal static class OgrTransformations
{
    private const int GeographicEpsg = 4674;

    public static string Wkt(SpatialReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        _ = reference.ExportToWkt(out var wkt, null);
        return wkt;
    }

    /// <exception cref="InvalidDataException">GDAL/PROJ cannot build the transformation.</exception>
    public static CoordinateTransformation ToWorking(SpatialReference source, string workingWkt)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingWkt);
        try
        {
            using var from = source.Clone();
            from.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
            using var to = new SpatialReference(workingWkt);
            to.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
            return new CoordinateTransformation(from, to);
        }
        catch (ApplicationException exception)
        {
            throw new InvalidDataException($"PROJ cannot transform to the working CRS: {exception.Message}", exception);
        }
    }

    /// <summary>The layer's extent as SIRGAS 2000 lon/lat (its corners transformed when its CRS is projected), else <c>null</c>.</summary>
    public static NtsEnvelope? GeographicExtent(OgrLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        using var reference = layer.GetSpatialRef();
        if (reference is null || GdbLayerProbe.Extent(layer) is not { } extent)
            return null;
        if (reference.IsGeographic() == 1)
            return extent;

        try
        {
            using var source = reference.Clone();
            source.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
            using var target = new SpatialReference(null);
            _ = target.ImportFromEPSG(GeographicEpsg);
            target.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
            using var transformation = new CoordinateTransformation(source, target);
            double[] xs = [extent.MinX, extent.MaxX, extent.MinX, extent.MaxX];
            double[] ys = [extent.MinY, extent.MinY, extent.MaxY, extent.MaxY];
            transformation.TransformPoints(4, xs, ys, new double[4]);
            var geographic = new NtsEnvelope();
            for (var i = 0; i < 4; i++)
            {
                if (double.IsFinite(xs[i]) && double.IsFinite(ys[i]))
                    geographic.ExpandToInclude(xs[i], ys[i]);
            }

            return geographic.IsNull ? null : geographic;
        }
        catch (ApplicationException)
        {
            return null;
        }
    }
}
