namespace GeoAssets.Core.MarkerOutlines;

/// <summary>What a Project marker shape's outline may be (XD01-511, <see cref="SvgPathOutline"/>).</summary>
public static class MarkerOutlineLimits
{
    /// <summary>The longest path data accepted, in characters (16 KB).</summary>
    public const int MaxTextLength = 16 * 1024;

    /// <summary>The longest pasted SVG document accepted, in characters (256 KB) — only its paths' <c>d</c> are kept.</summary>
    public const int MaxSvgTextLength = 256 * 1024;

    /// <summary>The most points of all rings once curves and arcs are flattened and the outline normalized.</summary>
    public const int MaxPoints = 2000;

    /// <summary>The most rings (sub-paths) of one outline.</summary>
    public const int MaxRings = 8;

    /// <summary>How far a flattened curve or arc may stray from the true one, in the normalized unit box (whose larger
    /// side spans 2): 0.005 — an eighth of a pixel in the map's 64 px marker images.</summary>
    public const double Tolerance = 0.005;

    /// <summary>The decimals a normalized coordinate keeps.</summary>
    public const int Decimals = 4;

    /// <summary>The most segments one curve or arc is flattened into.</summary>
    public const int MaxSegmentsPerCurve = 256;
}
