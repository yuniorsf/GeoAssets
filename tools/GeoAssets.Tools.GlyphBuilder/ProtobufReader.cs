namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>Reads the fields of a protobuf message (XD01-505) — enough to decode a glyph range back for <c>verify</c>.</summary>
internal static class ProtobufReader
{
    /// <summary>The fields of <paramref name="message"/>, in order; fixed-width fields are skipped.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a well-formed message.</exception>
    public static IReadOnlyList<ProtobufField> Fields(ReadOnlyMemory<byte> message)
    {
        var fields = new List<ProtobufField>();
        var position = 0;
        while (position < message.Length)
        {
            var tag = Varint(message.Span, ref position);
            var number = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            switch (wireType)
            {
                case 0:
                    fields.Add(new ProtobufField(number, wireType, Varint(message.Span, ref position), ReadOnlyMemory<byte>.Empty));
                    break;
                case 1:
                    position += 8;
                    break;
                case 2:
                    var length = (int)Varint(message.Span, ref position);
                    if (length < 0 || position + length > message.Length) throw new InvalidDataException("A length-delimited field runs past the message.");
                    fields.Add(new ProtobufField(number, wireType, 0, message.Slice(position, length)));
                    position += length;
                    break;
                case 5:
                    position += 4;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported wire type {wireType}.");
            }
        }

        return fields;
    }

    /// <summary>A zigzag-encoded varint as the signed number it holds.</summary>
    public static int ZigZag(ulong value) => (int)((uint)(value >> 1) ^ (uint)-(int)(value & 1));

    private static ulong Varint(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (position >= bytes.Length) throw new InvalidDataException("A varint runs past the message.");
            var b = bytes[position++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }

        throw new InvalidDataException("A varint is longer than 64 bits.");
    }
}
