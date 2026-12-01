using System.Globalization;
using System.Text;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>The glyph builder's <c>build</c> and <c>verify</c> commands (XD01-505).</summary>
internal static class GlyphBuilderCommands
{
    /// <summary>Writes every range of the font and its license under <c>{out}/{stack}/</c>; answers the exit code.</summary>
    public static async Task<int> BuildAsync(GlyphBuilderOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var directory = Path.Combine(options.OutputDirectory, options.FontStack);
        Directory.CreateDirectory(directory);

        using var rasterizer = new GlyphRasterizer(options.FontPath);
        int files = 0, glyphs = 0;
        long bytes = 0;
        for (var range = 0; range < GlyphConventions.RangeCount; range++)
        {
            var start = range * GlyphConventions.RangeSize;
            var name = GlyphConventions.RangeName(start);
            var rendered = rasterizer.RenderRange(start);
            var encoded = new GlyphRange(options.FontStack, name, rendered).Encode();
            await File.WriteAllBytesAsync(Path.Combine(directory, name + ".pbf"), encoded, cancellationToken);
            files++;
            glyphs += rendered.Count;
            bytes += encoded.Length;
            if (rendered.Count > 0)
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{name}.pbf  {rendered.Count,3} glyphs  {encoded.Length,7} bytes"));
        }

        File.Copy(options.LicensePath, Path.Combine(directory, Path.GetFileName(options.LicensePath)), overwrite: true);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"{rasterizer.FamilyName} → {directory}: {files} ranges, {glyphs} glyphs, {bytes} bytes."));
        return 0;
    }

    /// <summary>Decodes a range file and prints it and one of its glyphs; answers 1 when the file is not a sound range.</summary>
    public static async Task<int> VerifyAsync(GlyphBuilderOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        if (options.VerifyPath is not { } path) throw new ArgumentException("A verify run needs a range file.", nameof(options));
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var range = GlyphRange.Decode(bytes);
        var unsound = range.Glyphs.Where(g => g.Bitmap is not null && g.Bitmap.Length != (g.Width + 6) * (g.Height + 6)).ToList();
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"stack '{range.FontStack}', range {range.Range}, {range.Glyphs.Count} glyphs, {unsound.Count} with a bitmap of the wrong size."));

        if (range.Glyphs.FirstOrDefault(g => g.Id == options.VerifyCodePoint) is { } glyph)
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"glyph {glyph.Id}: width {glyph.Width}, height {glyph.Height}, left {glyph.Left}, top {glyph.Top}, advance {glyph.Advance}"));
            if (glyph.Bitmap is { } bitmap) await output.WriteAsync(Picture(bitmap, glyph.Width + 6));
        }
        else
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"glyph {options.VerifyCodePoint}: not in the range."));
        }

        return unsound.Count == 0 ? 0 : 1;
    }

    /// <summary>The distance field as text: '#' inside the outline (≥ 192), '+' within a pixel or so of it, '.' outside.</summary>
    private static string Picture(byte[] bitmap, int width)
    {
        var text = new StringBuilder();
        for (var i = 0; i < bitmap.Length; i++)
        {
            text.Append(bitmap[i] switch { >= 192 => '#', >= 160 => '+', _ => '.' });
            if ((i + 1) % width == 0) text.AppendLine();
        }

        return text.ToString();
    }
}
