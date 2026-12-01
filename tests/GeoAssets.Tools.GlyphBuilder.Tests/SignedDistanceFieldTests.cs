using FluentAssertions;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="SignedDistanceField"/>: TinySDF's encoding, round(255 × (1 − 0.25) − 255 / 8 × d), clamped.</summary>
public sealed class SignedDistanceFieldTests
{
    [Fact]
    public void Conventions_AreMapLibres()
    {
        GlyphConventions.FontSize.Should().Be(24);
        GlyphConventions.Border.Should().Be(3);
        GlyphConventions.Radius.Should().Be(8);
        GlyphConventions.Cutoff.Should().Be(0.25);
        GlyphConventions.RangeSize.Should().Be(256);
        GlyphConventions.RangeCount.Should().Be(256);
    }

    [Theory]
    [InlineData(0.0, 191)]
    [InlineData(1.0, 159)]
    [InlineData(-1.0, 223)]
    [InlineData(2.0, 128)]
    [InlineData(-2.0, 255)]
    [InlineData(-1.9, 252)]
    [InlineData(6.0, 0)]
    [InlineData(5.99, 0)]
    [InlineData(5.98, 1)]
    [InlineData(5.9, 3)]
    public void Encode_OutlineIs191_InsideMore_OutsideLess(double distance, int expected) =>
        SignedDistanceField.Encode(distance).Should().Be((byte)expected);

    [Theory]
    [InlineData(-100.0, 255)]
    [InlineData(-3.0, 255)]
    [InlineData(100.0, 0)]
    [InlineData(8.0, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(double.NegativeInfinity, 255)]
    public void Encode_Saturates(double distance, int expected) =>
        SignedDistanceField.Encode(distance).Should().Be((byte)expected);

    [Fact]
    public void Encode_RoundsHalfAwayFromZero() =>
        SignedDistanceField.Encode(2).Should().Be(128, "191.25 − 63.75 = 127.5");

    [Fact]
    public void Encode_IsMonotonicallyNonIncreasing_InTheDistance()
    {
        var previous = SignedDistanceField.Encode(-10);
        for (var d = -10.0; d <= 10.0; d += 0.01)
        {
            var current = SignedDistanceField.Encode(d);
            current.Should().BeLessThanOrEqualTo(previous, "at d = {0}", d);
            previous = current;
        }
    }

    [Fact]
    public void DistanceTo_IsTheNearestSegment()
    {
        OutlineSegment[] segments = [new(0, 0, 10, 0), new(0, 5, 10, 5)];

        SignedDistanceField.DistanceTo(segments, 5, 1).Should().BeApproximately(1, 1e-12);
        SignedDistanceField.DistanceTo(segments, 5, 4).Should().BeApproximately(1, 1e-12);
        SignedDistanceField.DistanceTo(segments, -3, -4).Should().BeApproximately(5, 1e-12, "beyond the end, the end point");
    }

    [Fact]
    public void DistanceTo_NoSegments_IsInfinite() =>
        SignedDistanceField.DistanceTo([], 0, 0).Should().Be(double.PositiveInfinity);

    [Fact]
    public void DistanceTo_NullSegments_Throws() =>
        FluentActions.Invoking(() => SignedDistanceField.DistanceTo(null!, 0, 0)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void SquaredDistanceTo_ADegenerateSegment_IsThePoint() =>
        new OutlineSegment(1, 1, 1, 1).SquaredDistanceTo(4, 5).Should().BeApproximately(25, 1e-12);

    [Fact]
    public void Render_ASquare_IsInsideHigh_OutsideLow_RowByRowFromTheTop()
    {
        OutlineSegment[] square = [new(2, 2, 6, 2), new(6, 2, 6, 6), new(6, 6, 2, 6), new(2, 6, 2, 2)];
        static bool Inside(double x, double y) => x is > 2 and < 6 && y is > 2 and < 6;

        var bitmap = SignedDistanceField.Render(square, Inside, 0, 0, 8, 10);

        bitmap.Should().HaveCount(80);
        bitmap[(4 * 8) + 4].Should().Be(SignedDistanceField.Encode(-1.5), "pixel (4, 4)'s center is 1.5 px inside");
        bitmap[(2 * 8) + 2].Should().Be(SignedDistanceField.Encode(-0.5));
        bitmap[(1 * 8) + 4].Should().Be(SignedDistanceField.Encode(0.5), "pixel (4, 1) is 0.5 px above the top edge");
        bitmap[(9 * 8) + 4].Should().Be(SignedDistanceField.Encode(3.5), "the last row is the bottom");
        bitmap[0].Should().Be(SignedDistanceField.Encode(Math.Sqrt((1.5 * 1.5) * 2)));
    }

    [Fact]
    public void Render_HonoursTheOrigin()
    {
        OutlineSegment[] edge = [new(0, 0, 0, 100)];

        var bitmap = SignedDistanceField.Render(edge, (x, _) => x < 0, -2, 0, 4, 1);

        bitmap.Should().Equal(
            SignedDistanceField.Encode(-1.5),
            SignedDistanceField.Encode(-0.5),
            SignedDistanceField.Encode(0.5),
            SignedDistanceField.Encode(1.5));
    }

    [Fact]
    public void Render_NullInside_Throws() =>
        FluentActions.Invoking(() => SignedDistanceField.Render([], null!, 0, 0, 1, 1)).Should().Throw<ArgumentNullException>();
}
