using FluentAssertions;
using Xunit;

namespace GeoAssets.Tools.GlyphBuilder.Tests;

/// <summary>XD01-505 — <see cref="ProtobufWriter"/> and <see cref="ProtobufReader"/>: the wire encodings a glyph range uses.</summary>
public sealed class ProtobufTests
{
    [Theory]
    [InlineData(0u, new byte[] { 0x08, 0x00 })]
    [InlineData(1u, new byte[] { 0x08, 0x01 })]
    [InlineData(127u, new byte[] { 0x08, 0x7F })]
    [InlineData(128u, new byte[] { 0x08, 0x80, 0x01 })]
    [InlineData(300u, new byte[] { 0x08, 0xAC, 0x02 })]
    [InlineData(uint.MaxValue, new byte[] { 0x08, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F })]
    public void UInt32_WritesTheTagThenTheVarint(uint value, byte[] expected) =>
        new ProtobufWriter().UInt32(1, value).ToArray().Should().Equal(expected);

    [Theory]
    [InlineData(0, 0ul)]
    [InlineData(-1, 1ul)]
    [InlineData(1, 2ul)]
    [InlineData(-2, 3ul)]
    [InlineData(int.MaxValue, 4294967294ul)]
    [InlineData(int.MinValue, 4294967295ul)]
    public void SInt32_IsZigZagEncoded_AndReadsBack(int value, ulong zigzag)
    {
        var field = ProtobufReader.Fields(new ProtobufWriter().SInt32(5, value).ToArray()).Should().ContainSingle().Subject;

        field.Number.Should().Be(5);
        field.WireType.Should().Be(0);
        field.Value.Should().Be(zigzag);
        ProtobufReader.ZigZag(field.Value).Should().Be(value);
    }

    [Fact]
    public void Tag_OfAHighFieldNumber_IsAMultiByteVarint()
    {
        var bytes = new ProtobufWriter().UInt32(16, 1).ToArray();

        bytes.Should().Equal(0x80, 0x01, 0x01);
        ProtobufReader.Fields(bytes).Should().ContainSingle().Which.Number.Should().Be(16);
    }

    [Fact]
    public void Bytes_IsLengthDelimited_AndReadsBackAsAPayload()
    {
        var bytes = new ProtobufWriter().Bytes(2, new byte[] { 9, 8, 7 }).ToArray();

        bytes.Should().Equal(0x12, 0x03, 9, 8, 7);
        var field = ProtobufReader.Fields(bytes).Should().ContainSingle().Subject;
        field.WireType.Should().Be(2);
        field.Payload.ToArray().Should().Equal(9, 8, 7);
    }

    [Fact]
    public void Bytes_Empty_IsATagAndAZeroLength()
    {
        var bytes = new ProtobufWriter().Bytes(2, ReadOnlySpan<byte>.Empty).ToArray();

        bytes.Should().Equal(0x12, 0x00);
        ProtobufReader.Fields(bytes).Should().ContainSingle().Which.Payload.Length.Should().Be(0);
    }

    [Fact]
    public void Bytes_LongerThan127_HasAMultiByteLength()
    {
        var payload = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();

        var bytes = new ProtobufWriter().Bytes(3, payload).ToArray();

        bytes.Take(3).Should().Equal(0x1A, 0xC8, 0x01);
        ProtobufReader.Fields(bytes).Should().ContainSingle().Which.Payload.ToArray().Should().Equal(payload);
    }

    [Fact]
    public void String_IsUtf8()
    {
        var field = ProtobufReader.Fields(new ProtobufWriter().String(1, "Ação").ToArray()).Should().ContainSingle().Subject;

        System.Text.Encoding.UTF8.GetString(field.Payload.Span).Should().Be("Ação");
        field.Payload.Length.Should().Be(6);
    }

    [Fact]
    public void NestedMessages_ReadBackInOrder()
    {
        var inner = new ProtobufWriter().UInt32(1, 65).String(2, "x").ToArray();
        var outer = new ProtobufWriter().String(1, "stack").Bytes(3, inner).Bytes(3, inner).UInt32(4, 7).ToArray();

        var fields = ProtobufReader.Fields(outer);

        fields.Select(f => f.Number).Should().Equal(1, 3, 3, 4);
        var nested = ProtobufReader.Fields(fields[1].Payload);
        nested.Select(f => f.Number).Should().Equal(1, 2);
        nested[0].Value.Should().Be(65ul);
        System.Text.Encoding.UTF8.GetString(nested[1].Payload.Span).Should().Be("x");
        fields[3].Value.Should().Be(7ul);
    }

    [Fact]
    public void Fields_OfAnEmptyMessage_AreNone() =>
        ProtobufReader.Fields(ReadOnlyMemory<byte>.Empty).Should().BeEmpty();

    [Fact]
    public void Fields_SkipFixedWidthFields()
    {
        byte[] message = [0x09, 1, 2, 3, 4, 5, 6, 7, 8, 0x15, 1, 2, 3, 4, 0x18, 0x05];

        ProtobufReader.Fields(message).Should().ContainSingle().Which.Should().Match<ProtobufField>(f => f.Number == 3 && f.Value == 5);
    }

    [Fact]
    public void Fields_ATruncatedVarint_Throws() =>
        FluentActions.Invoking(() => ProtobufReader.Fields(new byte[] { 0x08, 0x80 })).Should().Throw<InvalidDataException>();

    [Fact]
    public void Fields_ALengthPastTheEnd_Throws() =>
        FluentActions.Invoking(() => ProtobufReader.Fields(new byte[] { 0x12, 0x05, 1, 2 })).Should().Throw<InvalidDataException>();

    [Fact]
    public void Fields_AVarintLongerThan64Bits_Throws() =>
        FluentActions.Invoking(() => ProtobufReader.Fields(new byte[] { 0x08, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 }))
            .Should().Throw<InvalidDataException>();

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    public void Fields_AnUnsupportedWireType_Throws(int wireType) =>
        FluentActions.Invoking(() => ProtobufReader.Fields(new[] { (byte)((1 << 3) | wireType) })).Should().Throw<InvalidDataException>();
}
