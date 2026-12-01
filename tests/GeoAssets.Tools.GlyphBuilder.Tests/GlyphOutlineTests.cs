using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="GlyphOutline.Flatten"/>: lines kept, every curve cut into 16 segments, every contour closed.</summary>
public sealed class GlyphOutlineTests
{
    [Fact]
    public void CurveSteps_Is16() => GlyphOutline.CurveSteps.Should().Be(16);

    [Fact]
    public void Flatten_Null_Throws() =>
        FluentActions.Invoking(() => GlyphOutline.Flatten(null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void Flatten_AnEmptyPath_HasNoSegments()
    {
        using var path = new SKPath();

        GlyphOutline.Flatten(path).Should().BeEmpty();
    }

    [Fact]
    public void Flatten_AClosedPolygon_IsItsEdges_TheClosingOneIncluded()
    {
        using var path = new SKPath();
        path.MoveTo(0, 0);
        path.LineTo(10, 0);
        path.LineTo(10, 10);
        path.LineTo(0, 10);
        path.Close();

        GlyphOutline.Flatten(path).Should().Equal(
            new OutlineSegment(0, 0, 10, 0),
            new OutlineSegment(10, 0, 10, 10),
            new OutlineSegment(10, 10, 0, 10),
            new OutlineSegment(0, 10, 0, 0));
    }

    [Fact]
    public void Flatten_AContourAlreadyBackAtItsStart_GetsNoZeroLengthClosingSegment()
    {
        using var path = new SKPath();
        path.MoveTo(0, 0);
        path.LineTo(10, 0);
        path.LineTo(0, 0);
        path.Close();

        GlyphOutline.Flatten(path).Should().HaveCount(2);
    }

    [Fact]
    public void Flatten_OpenContours_AreClosed_AtTheNextMoveAndAtTheEnd()
    {
        using var path = new SKPath();
        path.MoveTo(0, 0);
        path.LineTo(10, 0);
        path.MoveTo(20, 20);
        path.LineTo(30, 20);

        GlyphOutline.Flatten(path).Should().Equal(
            new OutlineSegment(0, 0, 10, 0),
            new OutlineSegment(10, 0, 0, 0),
            new OutlineSegment(20, 20, 30, 20),
            new OutlineSegment(30, 20, 20, 20));
    }

    [Fact]
    public void Flatten_AQuad_Is16Segments_FromItsStartToItsEnd()
    {
        using var path = new SKPath();
        path.MoveTo(0, 0);
        path.QuadTo(5, 10, 10, 0);
        path.Close();

        var segments = GlyphOutline.Flatten(path);

        segments.Should().HaveCount(17, "16 for the curve and the closing line");
        AssertChained(segments.Take(16).ToList(), (0, 0), (10, 0));
        segments[8].X0.Should().BeApproximately(5, 1e-6, "t = 0.5 of a symmetric quad");
        segments[8].Y0.Should().BeApproximately(5, 1e-6);
    }

    [Fact]
    public void Flatten_ACubic_Is16Segments_FromItsStartToItsEnd()
    {
        using var path = new SKPath();
        path.MoveTo(0, 0);
        path.CubicTo(0, 10, 10, 10, 10, 0);
        path.Close();

        var segments = GlyphOutline.Flatten(path);

        segments.Should().HaveCount(17);
        AssertChained(segments.Take(16).ToList(), (0, 0), (10, 0));
        segments[8].X0.Should().BeApproximately(5, 1e-6);
        segments[8].Y0.Should().BeApproximately(7.5, 1e-6, "B(0.5) = (p0 + 3 p1 + 3 p2 + p3) / 8");
    }

    [Fact]
    public void Flatten_AConic_Is16Segments_OnItsCurve()
    {
        using var path = new SKPath();
        path.MoveTo(1, 0);
        path.ConicTo(1, 1, 0, 1, (float)(Math.Sqrt(2) / 2));
        path.Close();

        var segments = GlyphOutline.Flatten(path);

        segments.Should().HaveCount(17);
        AssertChained(segments.Take(16).ToList(), (1, 0), (0, 1));
        segments.Take(16).Should().OnlyContain(s => Math.Abs(Math.Sqrt((s.X1 * s.X1) + (s.Y1 * s.Y1)) - 1) < 1e-6,
            "a conic of weight √2/2 is a quarter of the unit circle");
    }

    [Fact]
    public void Flatten_TwoContours_AreFlattenedEachOnItsOwn()
    {
        using var path = new SKPath();
        path.AddRect(new SKRect(0, 0, 4, 4));
        path.AddCircle(10, 10, 2);

        var segments = GlyphOutline.Flatten(path);

        segments.Count(s => s.X0 <= 4 && s.X1 <= 4).Should().Be(4);
        segments.Count(s => s.X0 > 4).Should().Be(segments.Count - 4);
        (segments.Count - 4).Should().Be(4 * GlyphOutline.CurveSteps, "a circle is four conics");
    }

    private static void AssertChained(List<OutlineSegment> segments, (double X, double Y) from, (double X, double Y) to)
    {
        segments[0].X0.Should().BeApproximately(from.X, 1e-6);
        segments[0].Y0.Should().BeApproximately(from.Y, 1e-6);
        segments[^1].X1.Should().BeApproximately(to.X, 1e-6);
        segments[^1].Y1.Should().BeApproximately(to.Y, 1e-6);
        for (var i = 1; i < segments.Count; i++)
        {
            segments[i].X0.Should().Be(segments[i - 1].X1);
            segments[i].Y0.Should().Be(segments[i - 1].Y1);
        }
    }
}
