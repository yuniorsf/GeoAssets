using FluentAssertions;
using GeoAssets.Tools.GlyphBuilder.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="GlyphRasterizer"/> over the repository's DejaVu Sans.</summary>
public sealed class GlyphRasterizerTests : IDisposable
{
    private readonly GlyphRasterizer rasterizer = new(RepositoryPaths.Font);

    public void Dispose() => rasterizer.Dispose();

    [Fact]
    public void FamilyName_IsDejaVuSans() => rasterizer.FamilyName.Should().Be("DejaVu Sans");

    [Theory]
    [InlineData('A')]
    [InlineData('g')]
    [InlineData('é')]
    [InlineData('Ç')]
    public void Render_AGlyph_HasABitmapOfItsSizePlusTheBorder(char character)
    {
        var glyph = rasterizer.Render(character)!;

        glyph.Id.Should().Be(character);
        glyph.Width.Should().BePositive();
        glyph.Height.Should().BePositive();
        glyph.Advance.Should().BePositive();
        glyph.Bitmap.Should().NotBeNull().And.HaveCount((glyph.Width + 6) * (glyph.Height + 6));
    }

    [Fact]
    public void Render_A_IsInsideAtItsStrokes_OutsideAtTheBorder()
    {
        var glyph = rasterizer.Render('A')!;
        var bitmap = glyph.Bitmap!;
        var stride = glyph.Width + 6;

        bitmap.Max().Should().BeGreaterThan(191, "some pixel centers are inside the outline");
        bitmap[0].Should().BeLessThan(191, "the border's corner is outside");
        bitmap[^1].Should().BeLessThan(191);
        Enumerable.Range(0, stride).Select(i => bitmap[i]).Should().OnlyContain(b => b < 191, "the top border row is outside");
    }

    [Fact]
    public void Render_TopIsTheGlyphsTopAboveTheBaseline_MinusTheAscender()
    {
        var a = rasterizer.Render('A')!;
        var g = rasterizer.Render('g')!;
        var space = rasterizer.Render(' ')!;
        var ascender = -space.Top;

        ascender.Should().BePositive();
        a.Top.Should().BeNegative("'A' is shorter than the ascender");
        (a.Top + ascender).Should().Be(a.Height, "'A' sits on the baseline: its top above it is its height");
        (g.Height - (g.Top + ascender)).Should().BePositive("'g' descends below the baseline");
    }

    [Fact]
    public void Render_Space_HasAnAdvanceButNoBitmap()
    {
        var space = rasterizer.Render(' ')!;

        space.Id.Should().Be(32);
        space.Bitmap.Should().BeNull();
        space.Width.Should().Be(0);
        space.Height.Should().Be(0);
        space.Left.Should().Be(0);
        space.Advance.Should().BePositive();
    }

    [Fact]
    public void Render_ACodePointTheFontLacks_IsNull() =>
        rasterizer.Render(0x4E00).Should().BeNull("DejaVu Sans has no CJK ideographs");

    [Fact]
    public void Render_IsDeterministic()
    {
        var first = rasterizer.Render('g')!;
        using var other = new GlyphRasterizer(RepositoryPaths.Font);
        var second = other.Render('g')!;

        second.Should().BeEquivalentTo(first);
        second.Bitmap.Should().Equal(first.Bitmap);
    }

    [Fact]
    public void RenderRange_IsTheFontsGlyphsOfTheRange_InCodePointOrder()
    {
        var glyphs = rasterizer.RenderRange(0);

        glyphs.Should().NotBeEmpty();
        glyphs.Select(g => g.Id).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems().And.OnlyContain(id => id >= 0 && id <= 255);
        glyphs.Select(g => g.Id).Should().Contain([32, 'A', 'z', 0xE7]);
        glyphs.Where(g => g.Bitmap is not null).Should().OnlyContain(g => g.Bitmap!.Length == (g.Width + 6) * (g.Height + 6));
    }

    [Fact]
    public void RenderRange_OfTheSurrogates_IsEmpty() =>
        rasterizer.RenderRange(0xD800).Should().BeEmpty();

    [Fact]
    public void Constructor_AFileThatIsNotAFont_Throws() =>
        FluentActions.Invoking(() => new GlyphRasterizer(RepositoryPaths.License)).Should().Throw<InvalidOperationException>();
}
