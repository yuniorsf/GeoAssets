namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// One MapLibre glyph range file (XD01-505), <c>{range}.pbf</c>: <c>glyphs { stacks { name, range, glyphs { id, bitmap,
/// width, height, left, top, advance } } }</c> — fields 1/1–3/1–7 of MapLibre's <c>glyphs.proto</c>.
/// </summary>
internal sealed record GlyphRange(string FontStack, string Range, IReadOnlyList<GlyphRecord> Glyphs)
{
    /// <summary>The range as protobuf bytes: one font stack, its glyphs in code point order.</summary>
    public byte[] Encode()
    {
        var stack = new ProtobufWriter().String(1, FontStack).String(2, Range);
        foreach (var glyph in Glyphs) stack.Bytes(3, EncodeGlyph(glyph));
        return new ProtobufWriter().Bytes(1, stack.ToArray()).ToArray();
    }

    /// <summary>Reads a range back (its first font stack).</summary>
    /// <exception cref="InvalidDataException">The bytes are not a glyph range.</exception>
    public static GlyphRange Decode(ReadOnlyMemory<byte> bytes)
    {
        var stack = ProtobufReader.Fields(bytes).FirstOrDefault(f => f.Number == 1 && f.WireType == 2);
        if (stack.Number == 0) throw new InvalidDataException("The file holds no font stack.");

        string name = string.Empty, range = string.Empty;
        var glyphs = new List<GlyphRecord>();
        foreach (var field in ProtobufReader.Fields(stack.Payload))
        {
            if (field.Number == 1) name = System.Text.Encoding.UTF8.GetString(field.Payload.Span);
            else if (field.Number == 2) range = System.Text.Encoding.UTF8.GetString(field.Payload.Span);
            else if (field.Number == 3) glyphs.Add(DecodeGlyph(field.Payload));
        }

        return new GlyphRange(name, range, glyphs);
    }

    private static byte[] EncodeGlyph(GlyphRecord glyph)
    {
        var writer = new ProtobufWriter().UInt32(1, (uint)glyph.Id);
        if (glyph.Bitmap is { Length: > 0 } bitmap) writer.Bytes(2, bitmap);
        return writer
            .UInt32(3, (uint)glyph.Width)
            .UInt32(4, (uint)glyph.Height)
            .SInt32(5, glyph.Left)
            .SInt32(6, glyph.Top)
            .UInt32(7, (uint)glyph.Advance)
            .ToArray();
    }

    private static GlyphRecord DecodeGlyph(ReadOnlyMemory<byte> message)
    {
        int id = 0, width = 0, height = 0, left = 0, top = 0, advance = 0;
        byte[]? bitmap = null;
        foreach (var field in ProtobufReader.Fields(message))
        {
            switch (field.Number)
            {
                case 1: id = (int)field.Value; break;
                case 2: bitmap = field.Payload.ToArray(); break;
                case 3: width = (int)field.Value; break;
                case 4: height = (int)field.Value; break;
                case 5: left = ProtobufReader.ZigZag(field.Value); break;
                case 6: top = ProtobufReader.ZigZag(field.Value); break;
                case 7: advance = (int)field.Value; break;
            }
        }

        return new GlyphRecord(id, bitmap, width, height, left, top, advance);
    }
}
