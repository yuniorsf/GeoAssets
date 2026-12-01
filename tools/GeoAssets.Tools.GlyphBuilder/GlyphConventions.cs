namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// The conventions MapLibre GL JS reads glyph ranges with (XD01-505) — those of fontnik and of MapLibre's own TinySDF:
/// glyphs rendered at 24 px with a 3 px border, the distance field's radius 8 px and its edge at 1 − 0.25 of 255.
/// </summary>
internal static class GlyphConventions
{
    /// <summary>The size the glyphs are rendered at, in pixels (MapLibre scales a label's <c>text-size</c> from it).</summary>
    public const int FontSize = 24;

    /// <summary>The border around each glyph's bitmap, in pixels (MapLibre's <c>GLYPH_PBF_BORDER</c>).</summary>
    public const int Border = 3;

    /// <summary>How far from the outline, in pixels, the distance field reaches before it saturates.</summary>
    public const double Radius = 8;

    /// <summary>Where the outline sits in the field's 0–1 range, counted down from 1 (the edge is 255 × (1 − 0.25)).</summary>
    public const double Cutoff = 0.25;

    /// <summary>The code points of one range file.</summary>
    public const int RangeSize = 256;

    /// <summary>The number of range files MapLibre may ask for (code points 0–65535; it never asks for more).</summary>
    public const int RangeCount = 256;

    /// <summary>The range file name of the range starting at <paramref name="start"/>: <c>{start}-{start + 255}</c>.</summary>
    public static string RangeName(int start) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{start}-{start + RangeSize - 1}");
}
