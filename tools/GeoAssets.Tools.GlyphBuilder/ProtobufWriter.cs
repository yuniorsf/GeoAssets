using System.Text;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>The few protobuf wire encodings a glyph range uses (XD01-505): varints, zigzag varints and length-delimited fields.</summary>
internal sealed class ProtobufWriter
{
    private const int VarintWireType = 0;
    private const int LengthDelimitedWireType = 2;

    private readonly List<byte> bytes = [];

    /// <summary>Writes field <paramref name="field"/> as an unsigned varint.</summary>
    public ProtobufWriter UInt32(int field, uint value)
    {
        Tag(field, VarintWireType);
        Varint(value);
        return this;
    }

    /// <summary>Writes field <paramref name="field"/> as a zigzag-encoded signed varint (<c>sint32</c>).</summary>
    public ProtobufWriter SInt32(int field, int value)
    {
        Tag(field, VarintWireType);
        Varint(unchecked((uint)((value << 1) ^ (value >> 31))));
        return this;
    }

    /// <summary>Writes field <paramref name="field"/> as length-delimited bytes (<c>bytes</c> or an embedded message).</summary>
    public ProtobufWriter Bytes(int field, ReadOnlySpan<byte> value)
    {
        Tag(field, LengthDelimitedWireType);
        Varint((ulong)value.Length);
        foreach (var b in value) bytes.Add(b);
        return this;
    }

    /// <summary>Writes field <paramref name="field"/> as a UTF-8 <c>string</c>.</summary>
    public ProtobufWriter String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

    /// <summary>The bytes written so far.</summary>
    public byte[] ToArray() => [.. bytes];

    private void Tag(int field, int wireType) => Varint((ulong)((field << 3) | wireType));

    private void Varint(ulong value)
    {
        while (value >= 0x80)
        {
            bytes.Add((byte)(value | 0x80));
            value >>= 7;
        }

        bytes.Add((byte)value);
    }
}
