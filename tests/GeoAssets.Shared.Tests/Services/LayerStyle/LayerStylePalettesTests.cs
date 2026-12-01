using System.Text.RegularExpressions;
using FluentAssertions;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="LayerStylePalettes"/>: the palette list, sequential ramps sampled evenly (both ends included),
/// qualitative palettes cycled, custom/unknown palettes keeping the current colors.
/// </summary>
public sealed partial class LayerStylePalettesTests
{
    [GeneratedRegex("^#[0-9a-f]{6}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HexColor();

    private static IReadOnlyList<string> Anchors(string id) => LayerStylePalettes.Find(id)!.Anchors;

    [Fact]
    public void All_ListsTheSixPalettes_InOrder_WithLowercaseHexAnchors()
    {
        LayerStylePalettes.All.Select(p => p.Id).Should().Equal("viridis", "blues", "ylorrd", "set2", "traffic-light", "custom");
        LayerStylePalettes.All.Single(p => string.Equals(p.Id, LayerStylePalettes.Set2Id, StringComparison.Ordinal)).Kind.Should().Be(LayerStylePaletteKind.Qualitative);
        LayerStylePalettes.All.Single(p => string.Equals(p.Id, LayerStylePalettes.CustomId, StringComparison.Ordinal)).Should().Match<LayerStylePalette>(p =>
            p.Kind == LayerStylePaletteKind.Custom && p.Anchors.Count == 0);
        LayerStylePalettes.All.Where(p => p.Kind == LayerStylePaletteKind.Sequential).Select(p => p.Id)
            .Should().Equal("viridis", "blues", "ylorrd", "traffic-light");
        LayerStylePalettes.All.SelectMany(p => p.Anchors).Should().OnlyContain(c => HexColor().IsMatch(c));
        LayerStylePalettes.All.Should().OnlyContain(p => p.NameKey.StartsWith("layerStyle.palette.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VIRIDIS", "viridis")]
    [InlineData("Traffic-Light", "traffic-light")]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void Find_IgnoresCase(string? id, string? expected)
    {
        LayerStylePalettes.Find(id)?.Id.Should().Be(expected);
        if (expected is null) LayerStylePalettes.Find(id).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Colors_NoCount_IsEmpty(int count)
    {
        LayerStylePalettes.Colors(LayerStylePalettes.ViridisId, count).Should().BeEmpty();
        LayerStylePalettes.Colors(LayerStylePalettes.CustomId, count, ["#123456"]).Should().BeEmpty();
    }

    [Fact]
    public void Colors_Sequential_AsManyAsItsAnchors_IsItsAnchors()
    {
        LayerStylePalettes.Colors(LayerStylePalettes.ViridisId, 10).Should().Equal(Anchors(LayerStylePalettes.ViridisId));
        LayerStylePalettes.Colors(LayerStylePalettes.BluesId, 8).Should().Equal(Anchors(LayerStylePalettes.BluesId));
    }

    [Fact]
    public void Colors_Sequential_IncludesBothEnds()
    {
        var anchors = Anchors(LayerStylePalettes.YlOrRdId);

        var two = LayerStylePalettes.Colors(LayerStylePalettes.YlOrRdId, 2);
        var twelve = LayerStylePalettes.Colors(LayerStylePalettes.YlOrRdId, 12);

        two.Should().Equal(anchors[0], anchors[^1]);
        twelve.Should().HaveCount(12);
        twelve[0].Should().Be(anchors[0]);
        twelve[^1].Should().Be(anchors[^1]);
        twelve.Should().OnlyContain(c => HexColor().IsMatch(c));
        LayerStylePalettes.Colors(LayerStylePalettes.YlOrRdId, 1).Should().Equal(anchors[0]);
    }

    [Fact]
    public void Colors_Qualitative_CyclesItsColors()
    {
        var set2 = Anchors(LayerStylePalettes.Set2Id);

        var colors = LayerStylePalettes.Colors(LayerStylePalettes.Set2Id, set2.Count + 2);

        colors.Take(set2.Count).Should().Equal(set2);
        colors[set2.Count].Should().Be(set2[0]);
        colors[set2.Count + 1].Should().Be(set2[1]);
    }

    [Theory]
    [InlineData(LayerStylePalettes.CustomId)]
    [InlineData("no-such-palette")]
    [InlineData(null)]
    public void Colors_CustomOrUnknown_KeepsTheCurrentColors_FallbackPastTheirEnd(string? paletteId)
    {
        LayerStylePalettes.Colors(paletteId, 3, ["#111111", "#222222"])
            .Should().Equal("#111111", "#222222", LayerStylePalettes.FallbackColor);
        LayerStylePalettes.Colors(paletteId, 2).Should().Equal(LayerStylePalettes.FallbackColor, LayerStylePalettes.FallbackColor);
    }

    [Fact]
    public void DefaultFor_CategoriesAreSet2_RangesViridis()
    {
        LayerStylePalettes.DefaultFor(categories: true).Should().Be(LayerStylePalettes.Set2Id);
        LayerStylePalettes.DefaultFor(categories: false).Should().Be(LayerStylePalettes.ViridisId);
    }

    [Fact]
    public void Sample_InterpolatesLinearly_RoundingHalfAwayFromZero()
    {
        LayerStylePalettes.Sample(["#000000", "#ffffff"], 3).Should().Equal("#000000", "#808080", "#ffffff");
        LayerStylePalettes.Sample(["#000000", "#ff0000", "#0000ff"], 5)
            .Should().Equal("#000000", "#800000", "#ff0000", "#800080", "#0000ff");
    }

    [Fact]
    public void Sample_EdgeCases()
    {
        LayerStylePalettes.Sample([], 3).Should().BeEmpty();
        LayerStylePalettes.Sample(["#123456"], 0).Should().BeEmpty();
        LayerStylePalettes.Sample(["#123456"], 3).Should().Equal("#123456", "#123456", "#123456");
        LayerStylePalettes.Sample(["#zzzzzz", "#000000"], 2).Should().Equal(["#888888", "#000000"], "an unreadable anchor is grey");
        LayerStylePalettes.Sample(["#abc", "#000000"], 2)[0].Should().Be("#888888", "only #rrggbb anchors are read");

        var act = () => LayerStylePalettes.Sample(null!, 2);
        act.Should().Throw<ArgumentNullException>();
    }
}
