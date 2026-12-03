using FluentAssertions;
using GeoAssets.Ingestion.FileGeodatabase;
using Xunit;

namespace GeoAssets.Ingestion.Tests.FileGeodatabase;

public sealed class WorkingProjectionTests
{
    [Theory]
    [InlineData(-38.5, -12.97, 31984)]
    [InlineData(-46.63, -23.55, 31983)]
    [InlineData(-34.88, -8.05, 31985)]
    [InlineData(-72.5, -9.97, 31978)]
    public void EpsgFor_SouthernHemisphere_IsTheSirgas2000UtmSouthZone(double lon, double lat, int expected)
    {
        WorkingProjection.EpsgFor(lon, lat).Should().Be(expected);
    }

    [Theory]
    [InlineData(-59.5, 3.1, 31975)]
    [InlineData(-51.1, 0.5, 31976)]
    public void EpsgFor_NorthernHemisphere_IsTheSirgas2000UtmNorthZone(double lon, double lat, int expected)
    {
        WorkingProjection.EpsgFor(lon, lat).Should().Be(expected);
    }

    [Fact]
    public void WktFor_ASouthZone_DescribesThatUtmZone()
    {
        var wkt = WorkingProjection.WktFor(31984);

        wkt.Should().Contain("UTM").And.Contain("24S");
    }

    [Fact]
    public void WktFor_ANorthZone_DescribesThatUtmZone()
    {
        var wkt = WorkingProjection.WktFor(31975);

        wkt.Should().Contain("UTM").And.Contain("21N");
    }
}
