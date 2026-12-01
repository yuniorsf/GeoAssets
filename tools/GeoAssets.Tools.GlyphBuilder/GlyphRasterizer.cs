using SkiaSharp;

namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// Renders a font's glyphs as MapLibre reads them (XD01-505): the unhinted outline at <see cref="GlyphConventions.FontSize"/>
/// through SkiaSharp, its pixel bounds, metrics and signed distance field (<see cref="SignedDistanceField"/>) over a
/// <see cref="GlyphConventions.Border"/> px border. Unhinted outlines and exact distances keep the output the same on
/// every run.
/// </summary>
internal sealed class GlyphRasterizer : IDisposable
{
    private readonly SKTypeface typeface;
    private readonly SKFont font;
    private readonly int ascender;

    /// <summary>Opens the TrueType/OpenType font at <paramref name="fontPath"/>.</summary>
    /// <exception cref="InvalidOperationException">The file is not a font SkiaSharp can read.</exception>
    public GlyphRasterizer(string fontPath)
    {
        typeface = SKTypeface.FromFile(fontPath) ?? throw new InvalidOperationException($"'{fontPath}' is not a font SkiaSharp can read.");
        font = new SKFont(typeface, GlyphConventions.FontSize)
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
            BaselineSnap = false,
            Edging = SKFontEdging.Antialias,
        };
        ascender = (int)Math.Ceiling(-font.Metrics.Ascent);
    }

    /// <summary>The font's family name, e.g. <c>DejaVu Sans</c>.</summary>
    public string FamilyName => typeface.FamilyName;

    /// <summary>The glyph of <paramref name="codePoint"/>; <c>null</c> when the font has none.</summary>
    public GlyphRecord? Render(int codePoint)
    {
        var glyph = typeface.GetGlyph(codePoint);
        if (glyph == 0) return null;

        var advance = (int)Math.Round(font.GetGlyphWidths([glyph])[0], MidpointRounding.AwayFromZero);
        using var path = font.GetGlyphPath(glyph);
        if (path is null || path.IsEmpty || path.TightBounds.IsEmpty)
            return new GlyphRecord(codePoint, null, 0, 0, 0, -ascender, advance);

        var bounds = path.TightBounds;
        var left = (int)Math.Floor(bounds.Left);
        var right = (int)Math.Ceiling(bounds.Right);
        var top = (int)Math.Floor(bounds.Top);
        var bottom = (int)Math.Ceiling(bounds.Bottom);
        var width = right - left;
        var height = bottom - top;

        var segments = GlyphOutline.Flatten(path);
        var bitmap = SignedDistanceField.Render(
            segments,
            (x, y) => path.Contains((float)x, (float)y),
            left - GlyphConventions.Border,
            top - GlyphConventions.Border,
            width + (2 * GlyphConventions.Border),
            height + (2 * GlyphConventions.Border));

        return new GlyphRecord(codePoint, bitmap, width, height, left, -top - ascender, advance);
    }

    /// <summary>The glyphs the font has among the code points of the range starting at <paramref name="start"/>.</summary>
    public IReadOnlyList<GlyphRecord> RenderRange(int start)
    {
        var glyphs = new List<GlyphRecord>();
        for (var codePoint = start; codePoint < start + GlyphConventions.RangeSize; codePoint++)
        {
            if (codePoint is >= 0xD800 and <= 0xDFFF) continue;
            if (Render(codePoint) is { } glyph) glyphs.Add(glyph);
        }

        return glyphs;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        font.Dispose();
        typeface.Dispose();
    }
}
