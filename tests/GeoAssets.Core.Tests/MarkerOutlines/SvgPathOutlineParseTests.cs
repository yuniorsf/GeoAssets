using System.Globalization;
using System.Text;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using Xunit;

namespace GeoAssets.Core.Tests.MarkerOutlines;

/// <summary>
/// XD01-511 — <see cref="SvgPathOutline.Parse"/>'s grammar and refusals: every command absolute and relative, implicit
/// line-tos after a move-to, arc flags without separators, exponents, commas and whitespace, the strict start and end, a
/// new sub-path after a close-path, each <see cref="MarkerOutlineError"/> (with its <see cref="MarkerOutlineResult.Position"/>
/// for a syntax error) and every limit of <see cref="MarkerOutlineLimits"/> at its boundary.
/// </summary>
public sealed class SvgPathOutlineParseTests
{
    private const string UnitSquare = "M -1 -1 L 1 -1 L 1 1 L -1 1 Z";

    private static string OutlineOf(string pathData)
    {
        var result = SvgPathOutline.Parse(pathData);
        result.IsValid.Should().BeTrue($"'{pathData}' is valid path data, but it was refused: {result.Error} at {result.Position}");
        return result.Outline!;
    }

    // ── The grammar: every command, absolute and relative ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("M 0 0 L 10 0 L 10 10 L 0 10 Z")]
    [InlineData("m 0 0 l 10 0 l 0 10 l -10 0 z")]
    [InlineData("M0 0H10V10H0Z")]
    [InlineData("m0 0h10v10h-10z")]
    [InlineData("M 0 0 10 0 10 10 0 10 Z")]
    [InlineData("m 0 0 10 0 0 10 -10 0 z")]
    [InlineData("M0,0 L10,0 L10,10 L0,10 Z")]
    [InlineData("M 0 , 0 L 10 , 0 , 10 , 10 , 0 , 10 Z")]
    [InlineData("\t\r\n M\t0\n0\fL10 0\r\nL10 10 L0 10 Z \n\t")]
    [InlineData("M 0 0 L 1e1 0 L 1E1 1e+1 L 0 10e-0 Z")]
    [InlineData("M 0.0 0. L 10.000 .0 L +10 +10 L -0 10 Z")]
    [InlineData("M 5 5 m -5 -5 l 10 0 l 0 10 l -10 0 z")]
    [InlineData("M 0 0 L 10 0 L 10 10 L 0 10")]
    [InlineData("M 0 0 L 10 0 L 10 10 L 0 10 L 0 0 Z")]
    [InlineData("M 0 0 L 10 0 L 10 0 L 10 10 L 0 10 L 0 10 Z")]
    public void Parse_TheSameSquareSpelledEveryWay_NormalizesToTheUnitSquare(string pathData)
    {
        var result = SvgPathOutline.Parse(pathData);

        result.IsValid.Should().BeTrue($"{result.Error} at {result.Position}");
        result.Outline.Should().Be(UnitSquare);
        result.Rings.Should().Be(1);
        result.Points.Should().Be(4);
        result.Error.Should().BeNull();
        result.Position.Should().Be(-1);
        result.Message.Should().BeEmpty();
    }

    [Fact]
    public void Parse_NumbersRunTogether_AreSplitAtASignOrASecondDecimalPoint()
    {
        OutlineOf("M0 0L10-0L10 10L0 10Z").Should().Be(UnitSquare);
        OutlineOf("M0-0L.5.0L.5.5L0 .5Z").Should().Be(UnitSquare, "'.5.0' and '.5.5' are two numbers each");
    }

    [Theory]
    [InlineData("M 0 0 C 0 -10 10 -10 10 0 Z")]
    [InlineData("m 0 0 c 0 -10 10 -10 10 0 z")]
    public void Parse_CubicAbsoluteAndRelative_AreTheSame(string pathData) =>
        OutlineOf(pathData).Should().Be(OutlineOf("M 0 0 C 0 -10 10 -10 10 0 Z"));

    [Fact]
    public void Parse_SmoothCubic_ReflectsThePreviousControlPoint_AbsoluteAndRelative()
    {
        var spelledOut = OutlineOf("M 0 0 C 0 -10 10 -10 10 0 C 10 10 20 10 20 0 Z");

        OutlineOf("M 0 0 C 0 -10 10 -10 10 0 S 20 10 20 0 Z").Should().Be(spelledOut);
        OutlineOf("M 0 0 c 0 -10 10 -10 10 0 s 10 10 10 0 z").Should().Be(spelledOut);
    }

    [Fact]
    public void Parse_SmoothCubicWithoutAPreviousCubic_TakesTheCurrentPointAsItsFirstControl() =>
        OutlineOf("M 0 0 L 10 0 S 20 10 20 0 Z").Should().Be(OutlineOf("M 0 0 L 10 0 C 10 0 20 10 20 0 Z"));

    [Fact]
    public void Parse_QuadraticAndSmoothQuadratic_AbsoluteAndRelative_AreTheSame()
    {
        var spelledOut = OutlineOf("M 0 0 Q 5 -10 10 0 Q 15 10 20 0 Z");

        OutlineOf("M 0 0 Q 5 -10 10 0 T 20 0 Z").Should().Be(spelledOut);
        OutlineOf("m 0 0 q 5 -10 10 0 t 10 0 z").Should().Be(spelledOut);
    }

    [Fact]
    public void Parse_SmoothQuadraticAfterALine_TakesTheCurrentPointAsItsControl() =>
        OutlineOf("M 0 0 L 10 10 T 20 0 Z").Should().Be(OutlineOf("M 0 0 L 10 10 Q 10 10 20 0 Z"));

    [Theory]
    [InlineData("M 0 0 A 5 5 0 0 1 10 0 Z")]
    [InlineData("m 0 0 a 5 5 0 0 1 10 0 z")]
    [InlineData("M0 0A5 5 0 0110 0Z")]
    [InlineData("M0,0A5,5,0,0,1,10,0Z")]
    public void Parse_ArcAbsoluteAndRelative_FlagsWithOrWithoutSeparators_AreTheSame(string pathData) =>
        OutlineOf(pathData).Should().Be(OutlineOf("M 0 0 A 5 5 0 0 1 10 0 Z"));

    [Fact]
    public void Parse_ArcFlagsRunTogether_AsTheTicketSpellsThem()
    {
        // "a1 1 0 01 1 1": rx 1, ry 1, rotation 0, large-arc 0, sweep 1, then the end point (1, 1).
        OutlineOf("M 0 0 a1 1 0 01 1 1 L 0 1 Z").Should().Be(OutlineOf("M 0 0 a 1 1 0 0 1 1 1 L 0 1 Z"));
    }

    [Fact]
    public void Parse_ArcImplicitRepeat_ReadsASecondArc() =>
        OutlineOf("M 0 0 A 5 5 0 0 1 10 0 5 5 0 0 1 0 0 Z").Should().Be(OutlineOf("M 0 0 A 5 5 0 0 1 10 0 A 5 5 0 0 1 0 0 Z"));

    [Fact]
    public void Parse_ArcWithAZeroRadius_IsAStraightLine() =>
        OutlineOf("M 0 0 A 0 5 0 0 1 10 0 L 10 10 Z").Should().Be(OutlineOf("M 0 0 L 10 0 L 10 10 Z"));

    [Fact]
    public void Parse_ArcWithRadiiTooSmall_IsScaledUpToAHalfEllipse()
    {
        // A radius of 1 can't span 10: SVG scales it up to 5 — a half circle either way.
        OutlineOf("M 0 0 A 1 1 0 0 1 10 0 Z").Should().Be(OutlineOf("M 0 0 A 5 5 0 0 1 10 0 Z"));
    }

    [Fact]
    public void Parse_ArcFlags_PickTheFourDifferentArcs()
    {
        var arcs = new[] { "0 0", "0 1", "1 0", "1 1" }
            .Select(flags => OutlineOf($"M 0 0 A 10 10 0 {flags} 10 0 Z"))
            .ToList();

        arcs.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Parse_RotatedArc_DiffersFromTheUnrotatedOne() =>
        OutlineOf("M 0 0 A 10 4 30 0 1 10 0 Z").Should().NotBe(OutlineOf("M 0 0 A 10 4 0 0 1 10 0 Z"));

    // ── Sub-paths ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_ADrawingCommandAfterClose_StartsANewSubPathAtTheClosedOnesStart()
    {
        var result = SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 Z L 0 10 L -10 10 Z");

        result.Rings.Should().Be(2);
        result.Outline.Should().Be(OutlineOf("M 0 0 L 10 0 L 10 10 Z M 0 0 L 0 10 L -10 10 Z"));
    }

    [Fact]
    public void Parse_RelativeMoveAfterClose_IsRelativeToTheClosedSubPathsStart()
    {
        var result = SvgPathOutline.Parse("M 0 0 h 10 v 10 h -10 z m 20 0 h 10 v 10 h -10 z");

        result.Rings.Should().Be(2);
        result.Outline.Should().Be(OutlineOf("M 0 0 H 10 V 10 H 0 Z M 20 0 H 30 V 10 H 20 Z"));
    }

    [Fact]
    public void Parse_AMoveWithoutClose_StartsANewRing_TheFirstClosedImplicitly()
    {
        var result = SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 M 20 0 L 30 0 L 30 10");

        result.Rings.Should().Be(2);
        result.Outline.Should().Be(OutlineOf("M 0 0 L 10 0 L 10 10 Z M 20 0 L 30 0 L 30 10 Z"));
    }

    [Fact]
    public void Parse_ALoneMoveTo_IsDroppedAsARingWithoutArea()
    {
        var result = SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 L 0 10 Z M 5 5");

        result.Rings.Should().Be(1);
        result.Outline.Should().Be(UnitSquare);
    }

    // ── Refusals ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void Parse_NoText_IsEmpty(string? pathData)
    {
        var result = SvgPathOutline.Parse(pathData);

        result.Error.Should().Be(MarkerOutlineError.Empty);
        result.IsValid.Should().BeFalse();
        result.Outline.Should().BeNull();
        result.Position.Should().Be(-1);
        result.Rings.Should().Be(0);
        result.Points.Should().Be(0);
        result.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("L 0 0 L 10 0 L 10 10 Z", 0)]
    [InlineData("   L 0 0", 3)]
    [InlineData("0 0 L 10 0", 0)]
    [InlineData("Z", 0)]
    [InlineData("M 0 0 L 10 0 L 5 10 Z 5", 22)]
    [InlineData("M 0 0 L 10 0 L 5 10 z -1", 22)]
    [InlineData("M 0 0 L 10 x", 11)]
    [InlineData("M 0 0 X 1 1", 6)]
    [InlineData("M 0 0 L 10 0 L 5 10 Z ;", 22)]
    [InlineData("M 0", 3)]
    [InlineData("M", 1)]
    [InlineData("M 0 0 L", 7)]
    [InlineData("M 0 0 A 5 5 0 2 1 10 0 Z", 14)]
    [InlineData("M 0 0 A 5 5 0 0 x 10 0 Z", 16)]
    [InlineData("M 0 0 L 1e999 0 Z", 8)]
    [InlineData("M 0,,0 L 10 0 L 5 10 Z", 4)]
    [InlineData("M 0 0 C 1 1 2 2 Z", 16)]
    [InlineData("M 0 0 <script>alert(1)</script>", 6)]
    public void Parse_SyntaxError_IsRefusedAtItsPosition(string pathData, int position)
    {
        var result = SvgPathOutline.Parse(pathData);

        result.Error.Should().Be(MarkerOutlineError.Syntax);
        result.Position.Should().Be(position);
        result.IsValid.Should().BeFalse();
        result.Outline.Should().BeNull();
        result.Message.Should().Contain((position + 1).ToString(CultureInfo.InvariantCulture), "the message counts characters from 1");
    }

    [Theory]
    [InlineData("M 0 0 L 10 0 L 5 10 Z,")]
    [InlineData("M 0 0 L 10 0, L 5 10 Z")]
    [InlineData("M 0 0 L 10 0 L 5 10, Z")]
    [InlineData("M 0 0 L 1e 0 L 5 10 Z")]
    [InlineData("M 0 0 L 10 0 L 5 10 Z Z 1")]
    [InlineData("M 0 0 L . 0")]
    [InlineData("M 0 0 L - 0")]
    [InlineData("M 0 0 L NaN 0 L 5 10 Z")]
    [InlineData("M 0 0 L Infinity 0 L 5 10 Z")]
    [InlineData("M 0 0 B 1 1")]
    [InlineData("M 0 0 L 10 0 L 5 10 Z garbage")]
    public void Parse_OtherMalformedText_IsASyntaxError(string pathData) =>
        SvgPathOutline.Parse(pathData).Error.Should().Be(MarkerOutlineError.Syntax);

    [Theory]
    [InlineData("M 0 0 Z")]
    [InlineData("M 0 0")]
    [InlineData("M 0 0 L 10 0 Z")]
    [InlineData("M 0 0 L 10 0 L 20 0 Z")]
    [InlineData("M 0 0 L 10 10 L 20 20 L 5 5 Z")]
    [InlineData("M 5 5 L 5 5 L 5 5 Z")]
    [InlineData("M 0 0 H 10 H 0 Z M 0 5 V 15 Z")]
    [InlineData("M 0 0 L 0 0 L 0 0 Z M 1 1 Z")]
    public void Parse_NothingWithAnArea_IsDegenerate(string pathData)
    {
        var result = SvgPathOutline.Parse(pathData);

        result.Error.Should().Be(MarkerOutlineError.Degenerate);
        result.Position.Should().Be(-1);
        result.Outline.Should().BeNull();
    }

    [Fact]
    public void Parse_AFlatRingBesideARealOne_DropsOnlyTheFlatRing()
    {
        var result = SvgPathOutline.Parse("M 0 0 L 10 0 L 10 10 L 0 10 Z M 2 5 L 5 5 L 8 5 Z");

        result.Rings.Should().Be(1);
        result.Outline.Should().Be(UnitSquare);
    }

    // ── Limits at their boundaries ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Limits_AreTheTicketsValues()
    {
        MarkerOutlineLimits.MaxTextLength.Should().Be(16384);
        MarkerOutlineLimits.MaxSvgTextLength.Should().Be(262144);
        MarkerOutlineLimits.MaxPoints.Should().Be(2000);
        MarkerOutlineLimits.MaxRings.Should().Be(8);
        MarkerOutlineLimits.Tolerance.Should().Be(0.005);
        MarkerOutlineLimits.Decimals.Should().Be(4);
        MarkerOutlineLimits.MaxSegmentsPerCurve.Should().Be(256);
    }

    [Fact]
    public void Parse_TextOfExactlyTheMaximumLength_IsRead()
    {
        var text = "M 0 0 L 10 0 L 10 10 L 0 10 Z".PadRight(MarkerOutlineLimits.MaxTextLength);
        text.Length.Should().Be(16384);

        SvgPathOutline.Parse(text).Outline.Should().Be(UnitSquare);
    }

    [Fact]
    public void Parse_TextOneCharacterTooLong_IsRefusedUnread()
    {
        var text = "M 0 0 L 10 0 L 10 10 L 0 10 Z".PadRight(MarkerOutlineLimits.MaxTextLength + 1);

        var result = SvgPathOutline.Parse(text);

        result.Error.Should().Be(MarkerOutlineError.TooLong);
        result.Position.Should().Be(-1);
        result.Message.Should().Contain("16384");
    }

    [Fact]
    public void Parse_TooLongTextOfGarbage_IsTooLongNotASyntaxError() =>
        SvgPathOutline.Parse(new string('x', MarkerOutlineLimits.MaxTextLength + 1)).Error.Should().Be(MarkerOutlineError.TooLong);

    // A staircase: (0, 0), then `steps` times one right and one down, then back to x = 0 — 2 × steps + 2 distinct points.
    private static string Staircase(int steps, bool oneMore = false)
    {
        var text = new StringBuilder("M0 0");
        for (var i = 0; i < steps; i++) text.Append("h1v1");
        if (oneMore) text.Append("h1");
        return text.Append("H0Z").ToString();
    }

    [Fact]
    public void Parse_ExactlyTheMaximumPoints_IsAccepted()
    {
        var result = SvgPathOutline.Parse(Staircase(999));

        result.IsValid.Should().BeTrue($"{result.Error}");
        result.Points.Should().Be(MarkerOutlineLimits.MaxPoints);
        result.Rings.Should().Be(1);
    }

    [Fact]
    public void Parse_OnePointTooMany_IsTooManyPoints()
    {
        var result = SvgPathOutline.Parse(Staircase(999, oneMore: true));

        result.Error.Should().Be(MarkerOutlineError.TooManyPoints);
        result.Message.Should().Contain("2000");
    }

    [Fact]
    public void Parse_CurvesFlattenedPastTheLimit_AreTooManyPoints()
    {
        // 32 near-full circles of radius 1000 on endpoints 1 apart: each is cut into 256 segments, 8,192 points in all.
        var text = new StringBuilder("M 0 0");
        for (var i = 0; i < 16; i++) text.Append(" A 1000 1000 0 1 0 1 0 A 1000 1000 0 1 0 0 0");
        text.Append(" Z");

        SvgPathOutline.Parse(text.ToString()).Error.Should().Be(MarkerOutlineError.TooManyPoints);
    }

    private static string Squares(int count) =>
        string.Join(' ', Enumerable.Range(0, count).Select(i => $"M {3 * i} 0 h 2 v 2 h -2 z"));

    [Fact]
    public void Parse_ExactlyTheMaximumRings_IsAccepted()
    {
        var result = SvgPathOutline.Parse(Squares(8));

        result.IsValid.Should().BeTrue($"{result.Error}");
        result.Rings.Should().Be(MarkerOutlineLimits.MaxRings);
        result.Points.Should().Be(32);
    }

    [Fact]
    public void Parse_OneRingTooMany_IsTooManyRings()
    {
        var result = SvgPathOutline.Parse(Squares(9));

        result.Error.Should().Be(MarkerOutlineError.TooManyRings);
        result.Message.Should().Contain("8");
    }

    [Fact]
    public void Parse_ACurveNeedingMoreThanTheMaximumSegments_IsCutIntoExactlyThatMany()
    {
        // A near-full circle of radius 1000 between end points 1 apart: the arc alone would need ~1,400 steps at the
        // tolerance its end points' box implies — it gets 256, so the ring is its start, 255 points between and its end.
        var result = SvgPathOutline.Parse("M 0 0 A 1000 1000 0 1 0 1 0 Z");

        result.IsValid.Should().BeTrue($"{result.Error}");
        result.Points.Should().Be(MarkerOutlineLimits.MaxSegmentsPerCurve + 1);
    }

    [Fact]
    public void Parse_ManyCommandsJustUnderTheLimits_IsFast()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) SvgPathOutline.Parse(Staircase(999));

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    // ── Messages ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Message_EveryRefusal_HasAnEnglishMessage()
    {
        new[]
        {
            SvgPathOutline.Parse(null),
            SvgPathOutline.Parse(new string(' ', 5) + new string('x', MarkerOutlineLimits.MaxTextLength)),
            SvgPathOutline.Parse("L 0 0"),
            SvgPathOutline.Parse(Staircase(999, oneMore: true)),
            SvgPathOutline.Parse(Squares(9)),
            SvgPathOutline.Parse("M 0 0 Z"),
            SvgPathOutline.ParseSvg("<html/>"),
            SvgPathOutline.ParseSvg("<svg/>"),
        }.Should().OnlyContain(r => !r.IsValid && r.Message.Length > 0)
            .And.Subject.Select(r => r.Error).Should().OnlyHaveUniqueItems();
    }
}
