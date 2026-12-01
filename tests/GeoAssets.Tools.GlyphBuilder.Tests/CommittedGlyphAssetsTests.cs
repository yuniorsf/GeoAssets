using FluentAssertions;
using GeoAssets.Tools.GlyphBuilder.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>
/// XD01-505 — the committed glyphs MapLibre reads (<c>apps/GeoAssets.Shared/wwwroot/glyphs/DejaVuSans-Regular/</c>): all
/// 256 ranges, each a sound range of its own name in the stack the label layers ask for, and the font's license.
/// </summary>
public sealed class CommittedGlyphAssetsTests
{
    private static readonly string[] RangeNames =
        [.. Enumerable.Range(0, GlyphConventions.RangeCount).Select(i => GlyphConventions.RangeName(i * GlyphConventions.RangeSize))];

    public static TheoryData<string> Ranges() => new(RangeNames);

    [Fact]
    public void TheStack_HoldsExactlyTheRangesAndTheLicense()
    {
        var expected = RangeNames.Select(r => r + ".pbf").Append("LICENSE-DejaVu.txt");

        Directory.GetFiles(RepositoryPaths.CommittedStack).Select(Path.GetFileName).Should().BeEquivalentTo(expected);
        Directory.GetDirectories(RepositoryPaths.GlyphsDirectory).Select(Path.GetFileName).Should().Equal("DejaVuSans-Regular");
    }

    [Fact]
    public void TheLicense_IsTheFontsOwn() =>
        File.ReadAllBytes(Path.Combine(RepositoryPaths.CommittedStack, "LICENSE-DejaVu.txt")).Should().Equal(File.ReadAllBytes(RepositoryPaths.License));

    [Theory]
    [MemberData(nameof(Ranges))]
    public void EveryRange_DecodesAsItsOwnRange_WithSoundGlyphs(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var range = GlyphRange.Decode(File.ReadAllBytes(RepositoryPaths.CommittedRange(name)));
        var start = int.Parse(name.Split('-')[0], System.Globalization.CultureInfo.InvariantCulture);

        range.FontStack.Should().Be("DejaVuSans-Regular");
        range.Range.Should().Be(name);
        range.Glyphs.Select(g => g.Id).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        range.Glyphs.Where(g => g.Id < start || g.Id >= start + 256).Should().BeEmpty("a range holds only its own code points");
        foreach (var glyph in range.Glyphs)
        {
            glyph.Advance.Should().BeGreaterThanOrEqualTo(0, "glyph {0}", glyph.Id);
            if (glyph.Bitmap is null)
            {
                glyph.Width.Should().Be(0, "glyph {0} draws nothing", glyph.Id);
                glyph.Height.Should().Be(0, "glyph {0} draws nothing", glyph.Id);
            }
            else
            {
                glyph.Bitmap.Should().HaveCount((glyph.Width + 6) * (glyph.Height + 6), "glyph {0}", glyph.Id);
            }
        }
    }

    [Fact]
    public void TheLatinRange_HasTheLettersDigitsAndSpace_AndPortugueseAccents()
    {
        var ids = GlyphRange.Decode(File.ReadAllBytes(RepositoryPaths.CommittedRange("0-255"))).Glyphs.Select(g => g.Id).ToHashSet();

        ids.Should().Contain(Enumerable.Range('A', 26)).And.Contain(Enumerable.Range('a', 26)).And.Contain(Enumerable.Range('0', 10));
        ids.Should().Contain([' ', 'ç', 'ã', 'é', 'õ', 'Á', 'ñ']);
    }

    [Fact]
    public void ACJKRange_IsJustItsStack() =>
        GlyphRange.Decode(File.ReadAllBytes(RepositoryPaths.CommittedRange("19968-20223"))).Glyphs.Should().BeEmpty();
}
