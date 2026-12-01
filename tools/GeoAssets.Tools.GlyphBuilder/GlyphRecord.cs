namespace GeoAssets.Tools.GlyphBuilder;

/// <summary>
/// One glyph of a MapLibre glyph range (XD01-505), as its <c>glyph</c> protobuf message holds it: the Unicode code point
/// <see cref="Id"/>, its signed distance field <see cref="Bitmap"/> — (<see cref="Width"/> + 6) × (<see cref="Height"/> + 6)
/// bytes, row by row from the top; <c>null</c> for a glyph that draws nothing (a space) — and its metrics in pixels at
/// <see cref="GlyphConventions.FontSize"/>: <see cref="Left"/> the bearing from the pen, <see cref="Top"/> the glyph's top
/// above the baseline minus the font's ascender (fontnik's convention), <see cref="Advance"/> the pen's advance.
/// </summary>
internal sealed record GlyphRecord(int Id, byte[]? Bitmap, int Width, int Height, int Left, int Top, int Advance);
