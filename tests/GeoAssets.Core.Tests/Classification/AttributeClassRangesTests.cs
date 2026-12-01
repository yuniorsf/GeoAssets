using FluentAssertions;
using GeoAssets.Core.Classification;
using Xunit;

namespace GeoAssets.Core.Tests.Classification;

/// <summary>
/// XD01-502 — <see cref="AttributeClassRanges"/>: the range classes built from a store's minimum, maximum, inner breaks and
/// per-bucket counts. Every range is reported (empty ones with 0), counts of a bucket listed twice add up, the last range
/// ends at the maximum exactly, a single <c>min = max</c> range holds everything when the values are all equal, and bad
/// input (bucket numbers, a range that is not finite or inverted, mismatched lists, no breaks) is refused.
/// </summary>
public sealed class AttributeClassRangesTests
{
    // ── EqualInterval ─────────────────────────────────────────────────────────

    [Fact]
    public void EqualInterval_SplitsIntoRangesOfEqualWidth_WithEachBucketsCount()
    {
        var ranges = AttributeClassRanges.EqualInterval(0, 100, 4, [1, 2, 3, 4], [5, 6, 7, 8]);

        ranges.Should().Equal(
            AttributeClass.Range(0, 25, 5),
            AttributeClass.Range(25, 50, 6),
            AttributeClass.Range(50, 75, 7),
            AttributeClass.Range(75, 100, 8));
    }

    [Fact]
    public void EqualInterval_ReportsEmptyRanges_WithAZeroCount()
    {
        var ranges = AttributeClassRanges.EqualInterval(0, 10, 5, [1, 5], [3, 2]);

        ranges.Select(r => r.Count).Should().Equal(3, 0, 0, 0, 2);
        ranges.Should().HaveCount(5);
    }

    [Fact]
    public void EqualInterval_WithNoBuckets_ReportsEveryRangeEmpty()
    {
        var ranges = AttributeClassRanges.EqualInterval(-1, 1, 2, [], []);

        ranges.Should().Equal(AttributeClass.Range(-1, 0, 0), AttributeClass.Range(0, 1, 0));
    }

    [Fact]
    public void EqualInterval_AddsTheCountsOfABucketListedTwice()
    {
        var ranges = AttributeClassRanges.EqualInterval(0, 2, 2, [2, 1, 2], [1, 4, 10]);

        ranges.Select(r => r.Count).Should().Equal(4, 11);
    }

    [Fact]
    public void EqualInterval_EndsTheLastRangeAtTheMaximumExactly()
    {
        var ranges = AttributeClassRanges.EqualInterval(0.1, 0.7, 3, [3], [1]);

        ranges[^1].Max.Should().Be(0.7, "the last upper bound is the maximum itself, never min + classes·width");
        ranges[0].Min.Should().Be(0.1);
        ranges.Should().OnlyContain(r => r.Value == null);
    }

    [Fact]
    public void EqualInterval_ValuesAllEqual_IsASingleRange_HoldingEveryCount()
    {
        var ranges = AttributeClassRanges.EqualInterval(7.5, 7.5, 5, [1, 1], [3, 4]);

        ranges.Should().Equal(AttributeClass.Range(7.5, 7.5, 7));
    }

    [Fact]
    public void EqualInterval_OneClass_IsTheWholeRange()
    {
        AttributeClassRanges.EqualInterval(-3, 9, 1, [1], [12]).Should().Equal(AttributeClass.Range(-3, 9, 12));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void EqualInterval_WithFewerThanOneClass_Throws(int classes)
    {
        var act = () => AttributeClassRanges.EqualInterval(0, 1, classes, [], []);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName(nameof(classes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-2)]
    public void EqualInterval_WithABucketOutsideItsClasses_Throws(int bucket)
    {
        var act = () => AttributeClassRanges.EqualInterval(0, 1, 3, [1, bucket], [1, 1]);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("buckets");
    }

    [Fact]
    public void EqualInterval_ValuesAllEqual_StillRefusesABadBucket()
    {
        var act = () => AttributeClassRanges.EqualInterval(2, 2, 3, [9], [1]);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("buckets");
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(double.NaN, 1)]
    [InlineData(0, double.NaN)]
    [InlineData(double.NegativeInfinity, 1)]
    [InlineData(0, double.PositiveInfinity)]
    public void EqualInterval_WithARangeNotFiniteOrInverted_Throws(double min, double max)
    {
        var act = () => AttributeClassRanges.EqualInterval(min, max, 2, [], []);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName(nameof(max));
    }

    [Fact]
    public void EqualInterval_WithBucketsAndCountsOfDifferentLengths_Throws()
    {
        var act = () => AttributeClassRanges.EqualInterval(0, 1, 2, [1, 2], [1]);

        act.Should().Throw<ArgumentException>().WithParameterName("counts");
    }

    [Fact]
    public void EqualInterval_WithNullBucketsOrCounts_Throws()
    {
        var nullBuckets = () => AttributeClassRanges.EqualInterval(0, 1, 2, null!, []);
        var nullCounts = () => AttributeClassRanges.EqualInterval(0, 1, 2, [], null!);

        nullBuckets.Should().Throw<ArgumentNullException>().WithParameterName("buckets");
        nullCounts.Should().Throw<ArgumentNullException>().WithParameterName("counts");
    }

    // ── Quantiles ─────────────────────────────────────────────────────────────

    [Fact]
    public void Quantiles_RunsFromTheMinimumThroughTheBreaksToTheMaximum()
    {
        var ranges = AttributeClassRanges.Quantiles(1, 100, [10, 20, 50], [1, 2, 3, 4], [2, 3, 4, 5]);

        ranges.Should().Equal(
            AttributeClass.Range(1, 10, 2),
            AttributeClass.Range(10, 20, 3),
            AttributeClass.Range(20, 50, 4),
            AttributeClass.Range(50, 100, 5));
    }

    [Fact]
    public void Quantiles_EqualBreaks_KeepEveryClass_TheZeroWidthOneEmpty()
    {
        var ranges = AttributeClassRanges.Quantiles(1, 9, [5, 5], [1, 3], [4, 6]);

        ranges.Should().Equal(
            AttributeClass.Range(1, 5, 4),
            AttributeClass.Range(5, 5, 0),
            AttributeClass.Range(5, 9, 6));
    }

    [Fact]
    public void Quantiles_OneBreak_IsTwoClasses()
    {
        AttributeClassRanges.Quantiles(0, 4, [2], [2], [3]).Should().Equal(AttributeClass.Range(0, 2, 0), AttributeClass.Range(2, 4, 3));
    }

    [Fact]
    public void Quantiles_ValuesAllEqual_IsASingleRange_HoldingEveryCount()
    {
        var ranges = AttributeClassRanges.Quantiles(3, 3, [3, 3, 3], [4], [9]);

        ranges.Should().Equal(AttributeClass.Range(3, 3, 9));
    }

    [Fact]
    public void Quantiles_WithoutBreaks_Throws()
    {
        var empty = () => AttributeClassRanges.Quantiles(0, 1, [], [], []);
        var none = () => AttributeClassRanges.Quantiles(0, 1, null!, [], []);

        empty.Should().Throw<ArgumentException>().WithParameterName("breaks");
        none.Should().Throw<ArgumentNullException>().WithParameterName("breaks");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Quantiles_WithABucketOutsideItsClasses_Throws(int bucket)
    {
        var act = () => AttributeClassRanges.Quantiles(0, 10, [5], [bucket], [1]);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("buckets");
    }

    [Fact]
    public void Quantiles_WithAnInvertedRange_Throws()
    {
        var act = () => AttributeClassRanges.Quantiles(10, 0, [5], [], []);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("max");
    }

    [Fact]
    public void Quantiles_WithBucketsAndCountsOfDifferentLengths_Throws()
    {
        var act = () => AttributeClassRanges.Quantiles(0, 10, [5], [1], []);

        act.Should().Throw<ArgumentException>().WithParameterName("counts");
    }
}
