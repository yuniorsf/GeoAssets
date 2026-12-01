using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using Xunit;

namespace GeoAssets.Core.Tests.MarkerOutlines;

/// <summary>
/// XD01-511 — what <see cref="SvgPathOutline.Parse"/> makes of accepted path data: the outline centred on its box, the
/// box's larger side spanning −1 to 1, y kept down, at most 4 decimals and never "-0", one <c>M … Z</c> per ring (holes
/// kept), deterministic and stable when its own output is parsed again; curves and arcs flattened within
/// <see cref="MarkerOutlineLimits.Tolerance"/> of the true curve; and the helpers over a stored outline —
/// <see cref="SvgPathOutline.Rings"/>, <see cref="SvgPathOutline.Scaled"/> and <see cref="SvgPathOutline.VersionOf"/>.
/// </summary>
public sealed class SvgPathOutlineNormalizationTests
{
    private const double Rounding = 0.00005 * 1.5;

    private static string OutlineOf(string pathData)
    {
        var result = SvgPathOutline.Parse(pathData);
        result.IsValid.Should().BeTrue($"'{pathData}' was refused: {result.Error} at {result.Position}");
        return result.Outline!;
    }

    private static List<(double X, double Y)> Points(string outline) => [.. SvgPathOutline.Rings(outline).SelectMany(r => r)];

    // ── Centred, scaled, y down, 4 decimals ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_AWideRectangle_SpansMinusOneToOneAcrossAndKeepsItsAspect() =>
        OutlineOf("M 0 0 L 20 0 L 20 10 L 0 10 Z").Should().Be("M -1 -0.5 L 1 -0.5 L 1 0.5 L -1 0.5 Z");

    [Fact]
    public void Parse_ATallRectangle_SpansMinusOneToOneDown() =>
        OutlineOf("M 100 100 L 105 100 L 105 120 L 100 120 Z").Should().Be("M -0.25 -1 L 0.25 -1 L 0.25 1 L -0.25 1 Z");

    [Fact]
    public void Parse_KeepsYDown_ATriangleWithItsApexBelowStaysSo() =>
        OutlineOf("M 0 0 L 10 0 L 5 10 Z").Should().Be("M -1 -1 L 1 -1 L 0 1 Z", "SVG's y grows down, as the built-in shapes'");

    [Fact]
    public void Parse_ScaleAndPositionDoNotMatter()
    {
        var reference = OutlineOf("M 0 0 L 10 0 L 5 10 Z");

        OutlineOf("M 1000 -500 L 1100 -500 L 1050 -400 Z").Should().Be(reference);
        OutlineOf("M 0 0 L 0.001 0 L 0.0005 0.001 Z").Should().Be(reference);
        OutlineOf("M -3e5 2e5 L -2e5 2e5 L -2.5e5 3e5 Z").Should().Be(reference);
    }

    [Fact]
    public void Parse_KeepsAtMostFourDecimals_RoundedHalfAwayFromZero()
    {
        // Centre (1.5, 1.5), scale 2/3: x = 1 → -1/3.
        var outline = OutlineOf("M 0 0 L 3 0 L 1 3 Z");

        outline.Should().Be("M -1 -1 L 1 -1 L -0.3333 1 Z");
        outline.Split(' ').Where(t => t.Contains('.', StringComparison.Ordinal))
            .Should().OnlyContain(t => t.Length - t.IndexOf('.', StringComparison.Ordinal) - 1 <= 4);
    }

    [Fact]
    public void Parse_ATinyNegativeCoordinate_IsWrittenZero_NeverMinusZero()
    {
        // x = 0.99999 lies 0.00001 left of the centre: rounds to -0, written 0.
        var outline = OutlineOf("M 0 0 L 2 0 L 0.99999 2 Z");

        outline.Should().Be("M -1 -1 L 1 -1 L 0 1 Z");
        outline.Split(' ').Should().NotContain("-0");
    }

    [Fact]
    public void Parse_WritesInvariantNumbers_WhateverTheCurrentCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
            OutlineOf("M 0 0 L 3 0 L 1 3 Z").Should().Be("M -1 -1 L 1 -1 L -0.3333 1 Z");
            SvgPathOutline.Rings("M -1 -1 L 1 -1 L -0.3333 1 Z")[0][2].X.Should().Be(-0.3333);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Parse_EveryRingIsOneAbsoluteMoveLineClose_OfNumbersOnly()
    {
        var outline = OutlineOf("m 0 0 c 0 -10 10 -10 10 0 s 10 10 10 0 q 5 5 -10 10 t -10 0 a 5 5 0 0 1 0 -10 z m 4 2 h 2 v 2 h -2 z");

        outline.Should().MatchRegex(@"^(M -?\d+(\.\d{1,4})? -?\d+(\.\d{1,4})?( L -?\d+(\.\d{1,4})? -?\d+(\.\d{1,4})?)+ Z)( M -?\d+(\.\d{1,4})? -?\d+(\.\d{1,4})?( L -?\d+(\.\d{1,4})? -?\d+(\.\d{1,4})?)+ Z)*$");
        Points(outline).Should().OnlyContain(p => p.X >= -1 && p.X <= 1 && p.Y >= -1 && p.Y <= 1);
    }

    [Theory]
    [InlineData("M 0 0 L 10 0 L 5 10 Z")]
    [InlineData("M 0 0 C 0 -10 10 -10 10 0 S 20 10 20 0 Z")]
    [InlineData("M 0 0 A 5 3 20 1 1 10 2 Z M 2 0 L 4 0 L 3 1 Z")]
    [InlineData("M 13 7 Q 40 -9 33 21 T 2 19 Z")]
    public void Parse_TheOutlinesBoxIsCentredAndItsLargerSideSpansTwo(string pathData)
    {
        var points = Points(OutlineOf(pathData));
        var (minX, maxX, minY, maxY) = (points.Min(p => p.X), points.Max(p => p.X), points.Min(p => p.Y), points.Max(p => p.Y));

        Math.Max(maxX - minX, maxY - minY).Should().BeApproximately(2, 2 * Rounding);
        ((minX + maxX) / 2).Should().BeApproximately(0, 2 * Rounding);
        ((minY + maxY) / 2).Should().BeApproximately(0, 2 * Rounding);
    }

    [Fact]
    public void Parse_AFlatRingOutsideTheShape_IsDroppedAndDoesNotShrinkOrShiftWhatIsLeft()
    {
        // A pasted icon's hairline (a ring of three collinear points far right of the square) encloses nothing: it is
        // dropped, and the square left must still fill the unit box as on its own.
        var result = SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 L 0 10 Z M 20 5 L 30 5 L 40 5 Z");

        result.Rings.Should().Be(1);
        result.Outline.Should().Be("M -1 -1 L 1 -1 L 1 1 L -1 1 Z");
    }

    // ── Holes ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_ARingWithinAnother_IsKeptAsAHole()
    {
        var result = SvgPathOutline.Parse("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z");

        result.Rings.Should().Be(2);
        result.Points.Should().Be(8);
        result.Outline.Should().Be("M -1 -1 L 1 -1 L 1 1 L -1 1 Z M -0.4 -0.4 L 0.4 -0.4 L 0.4 0.4 L -0.4 0.4 Z");
    }

    [Fact]
    public void Parse_AHoleWoundEitherWay_IsTheSameHole_InsideIsEvenOdd()
    {
        var clockwise = OutlineOf("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z");
        var counter = OutlineOf("M 0 0 H 10 V 10 H 0 Z M 3 3 V 7 H 7 V 3 Z");

        SvgPathOutline.Rings(clockwise)[1].Should().BeEquivalentTo(SvgPathOutline.Rings(counter)[1]);
    }

    [Fact]
    public void Parse_TheRecloserOfTheTicket_IsASquareWithARoundHole()
    {
        var result = SvgPathOutline.Parse("M -1 -1 L 1 -1 L 1 1 L -1 1 Z M 0.55 0 A 0.55 0.55 0 1 0 -0.55 0 A 0.55 0.55 0 1 0 0.55 0 Z");

        result.Rings.Should().Be(2);
        var hole = SvgPathOutline.Rings(result.Outline)[1];
        hole.Should().HaveCountGreaterThan(16);
        hole.Should().OnlyContain(p => Math.Abs(Math.Sqrt((p.X * p.X) + (p.Y * p.Y)) - 0.55) <= Rounding * 2);
    }

    // ── Deterministic and stable ───────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> Shapes() => new()
    {
        "M 0 0 L 10 0 L 5 10 Z",
        "M 0 0 L 3 0 L 1 3 Z",
        "M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z",
        "M 0 0 C 0 -10 10 -10 10 0 S 20 10 20 0 Z",
        "M 0 1 C -0.35 0.45 -0.75 0.05 -0.75 -0.3 A 0.75 0.75 0 1 1 0.75 -0.3 C 0.75 0.05 0.35 0.45 0 1 Z M 0.3 -0.3 A 0.3 0.3 0 1 0 -0.3 -0.3 A 0.3 0.3 0 1 0 0.3 -0.3 Z",
        "M -1 0 A 0.6 0.6 0 1 1 0.2 0 A 0.6 0.6 0 1 1 -1 0 Z M -0.2 0 A 0.6 0.6 0 1 1 1 0 A 0.6 0.6 0 1 1 -0.2 0 Z",
        "M 13 7 Q 40 -9 33 21 T 2 19 Z",
        "M 0 0 A 5 3 20 1 1 10 2 Z",
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Parse_TheSameText_GivesTheSameOutlineEveryTime(string pathData)
    {
        var first = SvgPathOutline.Parse(pathData);

        Enumerable.Range(0, 5).Select(_ => SvgPathOutline.Parse(pathData)).Should().AllBeEquivalentTo(first);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Parse_ItsOwnOutline_IsAFixedPoint(string pathData)
    {
        var outline = OutlineOf(pathData);

        var again = SvgPathOutline.Parse(outline);

        again.Outline.Should().Be(outline, "an outline saved, then edited without change, must keep its version");
        SvgPathOutline.VersionOf(again.Outline!).Should().Be(SvgPathOutline.VersionOf(outline));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Parse_CountsMatchTheOutline(string pathData)
    {
        var result = SvgPathOutline.Parse(pathData);
        var rings = SvgPathOutline.Rings(result.Outline);

        result.Rings.Should().Be(rings.Count);
        result.Points.Should().Be(rings.Sum(r => r.Count));
        rings.Should().OnlyContain(r => r.Count >= 3);
    }

    // ── Flattening within the tolerance ────────────────────────────────────────────────────────────────────────────

    // A 100 × 100 box (so the unit box's transform is known: centre (50, 50), scale 0.02) whose bottom edge is the curve.
    private static void AssertWithinTolerance(string pathData, Func<double, (double X, double Y)> curve, bool alsoVerticesOnCurve = true)
    {
        var ring = SvgPathOutline.Rings(OutlineOf(pathData)).Should().ContainSingle().Subject;
        static (double X, double Y) Unit((double X, double Y) p) => ((p.X - 50) * 0.02, (p.Y - 50) * 0.02);

        // The curve is the ring from (1, 1) — path point (100, 100) — back round to (-1, 1); its polyline is that stretch.
        var start = ring.ToList().FindIndex(p => p == (1d, 1d));
        start.Should().BeGreaterThanOrEqualTo(0);
        var polyline = ring.Skip(start).ToList();
        polyline.Add(ring[0]);

        for (var i = 0; i <= 2000; i++)
        {
            var sample = Unit(curve(i / 2000.0));
            var nearest = Enumerable.Range(0, polyline.Count - 1).Min(k => DistanceToSegment(sample, polyline[k], polyline[k + 1]));
            nearest.Should().BeLessThanOrEqualTo(MarkerOutlineLimits.Tolerance + Rounding, $"at t = {i / 2000.0}");
        }

        if (!alsoVerticesOnCurve) return;
        var curvePoints = Enumerable.Range(0, 20001).Select(i => Unit(curve(i / 20000.0))).ToList();
        foreach (var vertex in polyline.Skip(1).SkipLast(1))
        {
            var off = Enumerable.Range(0, curvePoints.Count - 1).Min(k => DistanceToSegment(vertex, curvePoints[k], curvePoints[k + 1]));
            off.Should().BeLessThanOrEqualTo(2 * Rounding, $"the vertex {vertex} lies on the curve");
        }
    }

    private static double DistanceToSegment((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = (dx * dx) + (dy * dy);
        var t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / length, 0, 1);
        var (x, y) = (a.X + (t * dx) - p.X, a.Y + (t * dy) - p.Y);
        return Math.Sqrt((x * x) + (y * y));
    }

    [Fact]
    public void Parse_ACubic_IsFlattenedWithinTheTolerance() =>
        AssertWithinTolerance("M 0 0 L 100 0 L 100 100 C 66 40 33 40 0 100 Z", t =>
        {
            var u = 1 - t;
            return ((u * u * u * 100) + (3 * u * u * t * 66) + (3 * u * t * t * 33), (u * u * u * 100) + (3 * u * u * t * 40) + (3 * u * t * t * 40) + (t * t * t * 100));
        });

    [Fact]
    public void Parse_AQuadratic_IsFlattenedWithinTheTolerance() =>
        AssertWithinTolerance("M 0 0 L 100 0 L 100 100 Q 50 20 0 100 Z", t =>
        {
            var u = 1 - t;
            return ((u * u * 100) + (2 * u * t * 50), (u * u * 100) + (2 * u * t * 20) + (t * t * 100));
        });

    [Fact]
    public void Parse_AnEllipticalArc_IsFlattenedWithinTheTolerance() =>
        // Sweep 0 from (100, 100) to (0, 100) on the ellipse of centre (50, 100), radii 50 × 30: through its top, y = 70.
        AssertWithinTolerance("M 0 0 L 100 0 L 100 100 A 50 30 0 0 0 0 100 Z", t =>
            (50 + (50 * Math.Cos(Math.PI * t)), 100 - (30 * Math.Sin(Math.PI * t))));

    [Fact]
    public void Parse_ALoneMoveToFarAway_DoesNotLoosenTheTolerance() =>
        // The lone "M -900 -900" is dropped (it has no area), so the outline's box is the 100 × 100 one — and the arc must
        // still be within the tolerance of that box, not of a box stretched to the dropped point.
        AssertWithinTolerance("M -900 -900 M 0 0 L 100 0 L 100 100 A 50 30 0 0 0 0 100 Z", t =>
            (50 + (50 * Math.Cos(Math.PI * t)), 100 - (30 * Math.Sin(Math.PI * t))));

    [Fact]
    public void Parse_ARotatedArc_IsFlattenedWithinTheTolerance()
    {
        // Rotation 90 swaps the radii: 30 across, 50 down — from (100, 100) to (40, 100) on centre (70, 100), through y = 50.
        AssertWithinTolerance("M 0 0 L 100 0 L 100 100 L 100 100 A 50 30 90 0 0 40 100 L 0 100 Z", t =>
            t <= 0.5
                ? (70 + (30 * Math.Cos(Math.PI * t * 2)), 100 - (50 * Math.Sin(Math.PI * t * 2)))
                : (40 - ((t - 0.5) * 2 * 40), 100), alsoVerticesOnCurve: false);
    }

    [Fact]
    public void Parse_AFullCircleOfTwoArcs_StaysOnTheCircle()
    {
        var ring = SvgPathOutline.Rings(OutlineOf("M 1 0 A 1 1 0 1 1 -1 0 A 1 1 0 1 1 1 0 Z")).Should().ContainSingle().Subject;

        ring.Should().OnlyContain(p => Math.Abs(Math.Sqrt((p.X * p.X) + (p.Y * p.Y)) - 1) <= 2 * Rounding);
        // The chord of n equal steps strays 1 − cos(π / n) from the circle: within the tolerance, and not far finer.
        var sagitta = 1 - Math.Cos(Math.PI / ring.Count);
        sagitta.Should().BeLessThanOrEqualTo(MarkerOutlineLimits.Tolerance);
        ring.Count.Should().BeLessThan(200, "the flattening is adaptive, not the 256-segment cap");
    }

    [Fact]
    public void Parse_AStraightCurve_AddsNoSegmentsBeyondOne()
    {
        // A cubic whose control points split its chord evenly has no second difference: one segment.
        var result = SvgPathOutline.Parse("M 0 0 C 4 0 8 0 12 0 L 12 12 L 0 12 Z");

        result.Points.Should().Be(4);
    }

    // ── Rings / Scaled / VersionOf ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Rings_ReadsANormalizedOutline()
    {
        var rings = SvgPathOutline.Rings("M -1 -1 L 1 -1 L 1 1 L -1 1 Z M -0.4 -0.4 L 0.4 -0.4 L 0.4 0.4 Z");

        rings.Should().HaveCount(2);
        rings[0].Should().Equal((-1d, -1d), (1d, -1d), (1d, 1d), (-1d, 1d));
        rings[1].Should().Equal((-0.4, -0.4), (0.4, -0.4), (0.4, 0.4));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("m -1 -1 l 1 -1 l 1 1 z")]
    [InlineData("M -1 -1 L 1 -1 Z")]
    [InlineData("M -1 -1 L 1 -1 L 1 1")]
    [InlineData("M -1 -1 L 1 -1 L 1 1 Z garbage")]
    [InlineData("M -1 -1 L 1 -1 L 1 1 Z M")]
    [InlineData("M -1 -1 1 -1 1 1 Z")]
    [InlineData("M 1e0 -1 L 1 -1 L 1 1 Z")]
    [InlineData("M NaN -1 L 1 -1 L 1 1 Z")]
    [InlineData("M -1 -1 C 1 -1 1 1 1 1 Z")]
    [InlineData("M -1,-1 L 1,-1 L 1,1 Z")]
    [InlineData("<path d=\"M -1 -1 L 1 -1 L 1 1 Z\"/>")]
    public void Rings_AnythingButANormalizedOutline_IsEmpty(string? outline) =>
        SvgPathOutline.Rings(outline).Should().BeEmpty();

    [Fact]
    public void Scaled_DrawsTheOutlineAtARadiusAroundACentre()
    {
        SvgPathOutline.Scaled("M -1 -1 L 1 -1 L 1 1 L -1 1 Z", 8, 8, 6).Should().Be("M 2 2 L 14 2 L 14 14 L 2 14 Z");
        SvgPathOutline.Scaled("M -1 -1 L 1 -1 L 0 1 Z M -0.3333 0 L 0.3333 0 L 0 0.5 Z", 10, 20, 3)
            .Should().Be("M 7 17 L 13 17 L 10 23 Z M 9 20 L 11 20 L 10 21.5 Z");
    }

    [Fact]
    public void Scaled_RoundsToTwoDecimals_Invariantly()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            SvgPathOutline.Scaled("M -0.3333 -1 L 1 -1 L 0 1 Z", 0, 0, 1).Should().Be("M -0.33 -1 L 1 -1 L 0 1 Z");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("M 0 0 L 10 0 Z")]
    [InlineData("\"/><script>alert(1)</script>")]
    public void Scaled_AnUnreadableOutline_IsNull(string? outline) =>
        SvgPathOutline.Scaled(outline, 8, 8, 6).Should().BeNull();

    [Fact]
    public void VersionOf_IsTheFnv1a64HashAsSixteenLowerCaseHexDigits()
    {
        SvgPathOutline.VersionOf(string.Empty).Should().Be("cbf29ce484222325");
        SvgPathOutline.VersionOf("a").Should().Be("af63dc4c8601ec8c");
        SvgPathOutline.VersionOf("M -1 -1 L 1 -1 L 0 1 Z").Should().MatchRegex("^[0-9a-f]{16}$");
    }

    [Fact]
    public void VersionOf_IsStable_AndDiffersForADifferentOutline()
    {
        const string triangle = "M -1 -1 L 1 -1 L 0 1 Z";

        SvgPathOutline.VersionOf(triangle).Should().Be(SvgPathOutline.VersionOf(string.Concat("M -1 -1 L 1 -1 ", "L 0 1 Z")));
        SvgPathOutline.VersionOf(triangle).Should().NotBe(SvgPathOutline.VersionOf("M -1 -1 L 1 -1 L 0.0001 1 Z"));
        SvgPathOutline.VersionOf("é").Should().NotBe(SvgPathOutline.VersionOf("e"), "hashed as UTF-8 bytes");
    }

    [Fact]
    public void VersionOf_Null_Throws() =>
        FluentActions.Invoking(() => SvgPathOutline.VersionOf(null!)).Should().Throw<ArgumentNullException>();
}
