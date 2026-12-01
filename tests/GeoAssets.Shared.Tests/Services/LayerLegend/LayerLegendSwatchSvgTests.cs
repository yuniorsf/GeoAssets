using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerLegend;

/// <summary>
/// XD01-504 — <see cref="LayerLegendSwatchSvg"/>: the preview's shape, clamped sizes, dash, and transform (offset clamped to
/// ±4 then rotation about the center; a line only moves by its line offset), every number in invariant culture.
/// </summary>
public sealed class LayerLegendSwatchSvgTests
{
    private static LayerLegendSwatch Swatch(GeometryType? geometry = GeometryType.Point) =>
        new(geometry, "#111111", "#222222", 0.5, 2, 8, null, null);

    [Theory]
    [InlineData(GeometryType.Point, GeometryType.Point)]
    [InlineData(GeometryType.LineString, GeometryType.LineString)]
    [InlineData(GeometryType.Polygon, GeometryType.Polygon)]
    [InlineData(GeometryType.Raw, GeometryType.Polygon)]
    [InlineData(null, GeometryType.Polygon)]
    public void Shape_PointOrLine_ElseArea(GeometryType? geometry, GeometryType expected) =>
        LayerLegendSwatchSvg.Shape(Swatch(geometry)).Should().Be(expected);

    [Theory]
    [InlineData(1, "3")]
    [InlineData(5, "3.75")]
    [InlineData(8, "6")]
    [InlineData(40, "8")]
    public void PointRadius_ThreeQuartersClampedBetween3And8(double radius, string expected) =>
        LayerLegendSwatchSvg.PointRadius(Swatch() with { Radius = radius }).Should().Be(expected);

    [Theory]
    [InlineData(0.2, "1")]
    [InlineData(2.5, "2.5")]
    [InlineData(12, "5")]
    public void StrokeWidth_ClampedBetween1And5(double weight, string expected) =>
        LayerLegendSwatchSvg.StrokeWidth(Swatch() with { Weight = weight }).Should().Be(expected);

    [Theory]
    [InlineData(-0.5, "0")]
    [InlineData(0.333, "0.33")]
    [InlineData(1.7, "1")]
    public void FillOpacity_ClampedBetween0And1_TwoDecimals(double opacity, string expected) =>
        LayerLegendSwatchSvg.FillOpacity(Swatch() with { FillOpacity = opacity }).Should().Be(expected);

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("4 2", "4 2")]
    public void DashArray_BlankIsSolid(string? dash, string? expected) =>
        LayerLegendSwatchSvg.DashArray(Swatch() with { DashArray = dash }).Should().Be(expected);

    [Fact]
    public void Transform_NoOffsetNoRotation_IsNull()
    {
        LayerLegendSwatchSvg.Transform(Swatch()).Should().BeNull();
        LayerLegendSwatchSvg.Transform(Swatch() with { OffsetX = 0, OffsetY = 0, RotationAngle = 0 }).Should().BeNull();
    }

    [Fact]
    public void Transform_PointOffset_ClampedToFour()
    {
        LayerLegendSwatchSvg.Transform(Swatch() with { OffsetX = 10, OffsetY = -2 }).Should().Be("translate(4 -2)");
        LayerLegendSwatchSvg.Transform(Swatch() with { OffsetX = -99 }).Should().Be("translate(-4 0)");
    }

    [Fact]
    public void Transform_OffsetThenRotationAboutTheCenter()
    {
        LayerLegendSwatchSvg.Transform(Swatch(GeometryType.Polygon) with { OffsetY = 3, RotationAngle = 45 })
            .Should().Be("translate(0 3) rotate(45 12 12)");
        LayerLegendSwatchSvg.Transform(Swatch() with { RotationAngle = -30 }).Should().Be("rotate(-30 12 12)");
    }

    [Fact]
    public void Transform_Line_MovesOnlyByItsLineOffset_AndIsNeverRotated()
    {
        var line = Swatch(GeometryType.LineString) with { OffsetX = 3, OffsetY = 3, RotationAngle = 90 };

        LayerLegendSwatchSvg.Transform(line).Should().BeNull();
        LayerLegendSwatchSvg.Transform(line with { LineOffset = 6 }).Should().Be("translate(0 4)");
        LayerLegendSwatchSvg.Transform(line with { LineOffset = -1.5 }).Should().Be("translate(0 -1.5)");
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Transform_NonFiniteOffset_IsIgnored(double offset) =>
        LayerLegendSwatchSvg.Transform(Swatch() with { OffsetX = offset, OffsetY = offset }).Should().BeNull();

    [Fact]
    public void Numbers_AreInvariant_UnderABrazilianCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pt-BR");
            var swatch = Swatch() with { Radius = 5, Weight = 2.5, FillOpacity = 0.25, OffsetX = 1.5, OffsetY = -2.25, RotationAngle = 12.5 };

            LayerLegendSwatchSvg.Number(1234.567).Should().Be("1234.57");
            LayerLegendSwatchSvg.PointRadius(swatch).Should().Be("3.75");
            LayerLegendSwatchSvg.StrokeWidth(swatch).Should().Be("2.5");
            LayerLegendSwatchSvg.FillOpacity(swatch).Should().Be("0.25");
            LayerLegendSwatchSvg.Transform(swatch).Should().Be("translate(1.5 -2.25) rotate(12.5 12 12)");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    [Fact]
    public void NullSwatch_Throws()
    {
        var calls = new Action[]
        {
            () => LayerLegendSwatchSvg.Shape(null!),
            () => LayerLegendSwatchSvg.PointRadius(null!),
            () => LayerLegendSwatchSvg.StrokeWidth(null!),
            () => LayerLegendSwatchSvg.FillOpacity(null!),
            () => LayerLegendSwatchSvg.DashArray(null!),
            () => LayerLegendSwatchSvg.Transform(null!),
        };

        foreach (var call in calls) call.Should().Throw<ArgumentNullException>();
    }
}
