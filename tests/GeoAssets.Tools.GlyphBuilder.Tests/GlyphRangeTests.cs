using FluentAssertions;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="GlyphRange"/>: MapLibre's <c>glyphs.proto</c> written and read back.</summary>
public sealed class GlyphRangeTests
{
    private static readonly GlyphRecord Letter = new('A', [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42], 1, 0, -2, -5, 15);

    private static readonly GlyphRecord Space = new(32, null, 0, 0, 0, -23, 8);

    [Theory]
    [InlineData(0, "0-255")]
    [InlineData(256, "256-511")]
    [InlineData(65280, "65280-65535")]
    public void RangeName_IsStartDashEnd(int start, string expected) =>
        GlyphConventions.RangeName(start).Should().Be(expected);

    [Fact]
    public void RangeNames_CoverTheBasicMultilingualPlane_InOrder()
    {
        var names = Enumerable.Range(0, GlyphConventions.RangeCount).Select(i => GlyphConventions.RangeName(i * GlyphConventions.RangeSize)).ToList();

        names.Should().OnlyHaveUniqueItems().And.HaveCount(256);
        names[0].Should().Be("0-255");
        names[^1].Should().Be("65280-65535");
    }

    [Fact]
    public void EncodeDecode_RoundTrips_NegativeMetricsAndAMissingBitmap()
    {
        var range = new GlyphRange("DejaVuSans-Regular", "0-255", [Space, Letter]);

        var decoded = GlyphRange.Decode(range.Encode());

        decoded.FontStack.Should().Be("DejaVuSans-Regular");
        decoded.Range.Should().Be("0-255");
        decoded.Glyphs.Should().HaveCount(2);
        decoded.Glyphs[0].Should().BeEquivalentTo(Space);
        decoded.Glyphs[1].Should().BeEquivalentTo(Letter, o => o.Excluding(g => g.Bitmap));
        decoded.Glyphs[1].Bitmap.Should().Equal(Letter.Bitmap);
    }

    [Fact]
    public void Encode_IsOneStack_NameRangeThenGlyphs()
    {
        var bytes = new GlyphRange("S", "0-255", [Space, Letter]).Encode();

        var top = ProtobufReader.Fields(bytes).Should().ContainSingle().Subject;
        top.Number.Should().Be(1);
        ProtobufReader.Fields(top.Payload).Select(f => f.Number).Should().Equal(1, 2, 3, 3);
    }

    [Fact]
    public void Encode_AGlyphWithoutABitmap_HasNoBitmapField_AndAnEmptyBitmapIsLeftOutToo()
    {
        var bytes = new GlyphRange("S", "0-255", [Space, Space with { Id = 33, Bitmap = [] }]).Encode();

        var stack = ProtobufReader.Fields(ProtobufReader.Fields(bytes)[0].Payload);
        foreach (var glyph in stack.Where(f => f.Number == 3))
            ProtobufReader.Fields(glyph.Payload).Select(f => f.Number).Should().Equal(1, 3, 4, 5, 6, 7);
        GlyphRange.Decode(bytes).Glyphs.Should().OnlyContain(g => g.Bitmap == null);
    }

    [Fact]
    public void Encode_TheGlyphFields_AreMapLibres()
    {
        var bytes = new GlyphRange("S", "0-255", [Letter]).Encode();

        var glyph = ProtobufReader.Fields(ProtobufReader.Fields(ProtobufReader.Fields(bytes)[0].Payload)[2].Payload);

        glyph.Select(f => (f.Number, f.WireType)).Should().Equal((1, 0), (2, 2), (3, 0), (4, 0), (5, 0), (6, 0), (7, 0));
        glyph[0].Value.Should().Be(65ul);
        glyph[4].Value.Should().Be(3ul, "left −2 is zigzag 3 (sint32)");
        glyph[5].Value.Should().Be(9ul, "top −5 is zigzag 9 (sint32)");
        glyph[6].Value.Should().Be(15ul);
    }

    [Fact]
    public void Encode_AnEmptyRange_IsJustItsStack()
    {
        var decoded = GlyphRange.Decode(new GlyphRange("S", "65024-65279", []).Encode());

        decoded.Range.Should().Be("65024-65279");
        decoded.Glyphs.Should().BeEmpty();
    }

    [Fact]
    public void Decode_IgnoresUnknownFields()
    {
        var stack = new ProtobufWriter().String(1, "S").UInt32(9, 1).String(2, "0-255").ToArray();
        var bytes = new ProtobufWriter().UInt32(2, 7).Bytes(1, stack).ToArray();

        var decoded = GlyphRange.Decode(bytes);

        decoded.FontStack.Should().Be("S");
        decoded.Range.Should().Be("0-255");
    }

    [Fact]
    public void Decode_BytesWithoutAStack_Throw() =>
        FluentActions.Invoking(() => GlyphRange.Decode(new ProtobufWriter().UInt32(1, 5).ToArray())).Should().Throw<InvalidDataException>();

    [Fact]
    public void Decode_NoBytes_Throw() =>
        FluentActions.Invoking(() => GlyphRange.Decode(ReadOnlyMemory<byte>.Empty)).Should().Throw<InvalidDataException>();
}
