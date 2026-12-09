using FluentAssertions;
using GeoAssets.Ingestion.Sources;
using NetTopologySuite.Geometries;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Sources;

public sealed class GeometrySanityTests
{
    [Fact]
    public void Thresholds_MirrorTheShapefileProbe()
    {
        GeometrySanity.SampleSize.Should().Be(10_000);
        GeometrySanity.MinShapesForSpreadCheck.Should().Be(1_000);
        GeometrySanity.MinDistinctXShare.Should().Be(0.01);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(999, 1)]
    [InlineData(999, 0)]
    public void FindSpreadDefect_FewerShapesThanTheMinimum_IsNeverADefect(int sampled, int distinct)
    {
        GeometrySanity.FindSpreadDefect(sampled, distinct).Should().BeNull();
    }

    [Theory]
    [InlineData(1_000, 10)]
    [InlineData(1_000, 500)]
    [InlineData(10_000, 100)]
    [InlineData(10_000, 10_000)]
    public void FindSpreadDefect_EnoughDistinctXValues_IsNotADefect(int sampled, int distinct)
    {
        GeometrySanity.FindSpreadDefect(sampled, distinct).Should().BeNull();
    }

    [Theory]
    [InlineData(1_000, 9)]
    [InlineData(1_000, 1)]
    [InlineData(10_000, 99)]
    [InlineData(5_000, 0)]
    public void FindSpreadDefect_TooFewDistinctXValues_DescribesTheDefect(int sampled, int distinct)
    {
        GeometrySanity.FindSpreadDefect(sampled, distinct).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void FindAreaDefect_LayerInsideTheArea_IsNull()
    {
        var area = new Envelope(-40, -38, -14, -12);

        GeometrySanity.FindAreaDefect(new Envelope(-39.5, -38.5, -13.5, -12.5), area).Should().BeNull();
    }

    [Fact]
    public void FindAreaDefect_LayerEqualToTheArea_IsNull()
    {
        var area = new Envelope(-40, -38, -14, -12);

        GeometrySanity.FindAreaDefect(new Envelope(area), area).Should().BeNull();
    }

    [Fact]
    public void FindAreaDefect_LayerFarFromTheArea_DescribesTheDefect()
    {
        var area = new Envelope(-40, -38, -14, -12);

        GeometrySanity.FindAreaDefect(new Envelope(10, 12, 40, 42), area).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void FindAreaDefect_LayerPartlyFarOutsideTheArea_DescribesTheDefect()
    {
        var area = new Envelope(-40, -38, -14, -12);

        GeometrySanity.FindAreaDefect(new Envelope(-39, 30, -13, -12.5), area).Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(1, 100, true)]
    [InlineData(39, 5_167_746, true)]
    [InlineData(2, 100, false)]
    [InlineData(1, 1, false)]
    [InlineData(0, 0, false)]
    [InlineData(-1, 100, false)]
    public void IsToleratedOutsideArea_AtMostOnePercentOfTheFeatures(long outside, long total, bool tolerated)
    {
        GeometrySanity.IsToleratedOutsideArea(outside, total).Should().Be(tolerated);
    }
}
