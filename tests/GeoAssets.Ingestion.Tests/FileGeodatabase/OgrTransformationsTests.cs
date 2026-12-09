using FluentAssertions;
using GeoAssets.Ingestion.FileGeodatabase;
using GeoAssets.Provider.Gdal;
using OSGeo.OSR;
using Xunit;
using NtsEnvelope = NetTopologySuite.Geometries.Envelope;
using OgrEnvelope = OSGeo.OGR.Envelope;

namespace GeoAssets.Ingestion.Tests.FileGeodatabase;

/// <summary>XD01-627: the expected area placed in a layer's CRS, for counting the features outside it.</summary>
public sealed class OgrTransformationsTests
{
    private static readonly NtsEnvelope Area = new(-38.7, -38.3, -13.17, -12.77);

    private static SpatialReference Epsg(int code)
    {
        GdalNativeInitializer.EnsureInitialized();
        var reference = new SpatialReference(null);
        _ = reference.ImportFromEPSG(code);
        return reference;
    }

    private static NtsEnvelope EnvelopeOf(OSGeo.OGR.Geometry geometry)
    {
        using var envelope = new OgrEnvelope();
        geometry.GetEnvelope(envelope);
        return new NtsEnvelope(envelope.MinX, envelope.MaxX, envelope.MinY, envelope.MaxY);
    }

    [Fact]
    public void AreaIn_AGeographicCrs_IsTheAreaAsItIs()
    {
        using var sirgas = Epsg(4674);

        using var polygon = OgrTransformations.AreaIn(sirgas, Area);

        polygon.Should().NotBeNull();
        EnvelopeOf(polygon!).Should().Be(Area);
    }

    [Fact]
    public void AreaIn_AProjectedCrs_IsTheAreaInItsMetres()
    {
        using var utm24S = Epsg(31984);

        using var polygon = OgrTransformations.AreaIn(utm24S, Area);

        polygon.Should().NotBeNull();
        var envelope = EnvelopeOf(polygon!);
        envelope.MinX.Should().BeInRange(525_000, 540_000, "-38.7° is about 32 km east of zone 24's -39° meridian (false easting 500 km)");
        envelope.MaxX.Should().BeInRange(570_000, 580_000, "-38.3° is about 76 km east of it");
        envelope.MinY.Should().BeInRange(8_540_000, 8_550_000, "-13.17° is about 1,456 km south of the equator, northing 10,000 km less that");
        envelope.MaxY.Should().BeInRange(8_585_000, 8_595_000);
        polygon!.GetGeometryRef(0).GetPointCount().Should().BeGreaterThan(5, "the edges are densified before they are projected");
    }
}
